using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The local functions of a function that C++ writes as closures of their own type. Those that call themselves, alone or
/// through each other (#4952), would own themselves if they captured the variable they are held in, and nothing they
/// capture would ever be freed: each is given the functions it calls with every call, <c>fib(fib, n)</c>, and captures
/// none of them. One that is only called (#4982) needs no <c>std::function</c>, which a compiler does not inline.
/// </summary>
internal sealed class CppRecursiveFunctions {

  private readonly Dictionary<IrLocal, Group> _groups = [];

  private readonly Dictionary<IrStmt, List<Group>> _places = new(ReferenceEqualityComparer.Instance);

  private readonly HashSet<IrLocal> _held = [];

  /// <summary>How many variables a function that is only called may hold, those of the functions it calls included: a closure that captures it copies them.</summary>
  private const int MostHeld = 16;

  /// <summary>How C++ holds a local function.</summary>
  public enum Form {

    /// <summary>A closure that is given itself and those it calls each other with.</summary>
    GivenItself,

    /// <summary>A closure that is only called.</summary>
    Called,

    /// <summary>A <c>std::function</c>, as it is a value too, which has its value before every call.</summary>
    Value

  }

  /// <summary>Functions that reach each other through what they capture, or one that does not reach itself.</summary>
  /// <param name="Members">The variables with their functions, in the order they are assigned.</param>
  /// <param name="IsNamed">Whether anything but the functions themselves names one of them.</param>
  /// <param name="Form">How C++ holds them.</param>
  public sealed record Group(IReadOnlyList<(IrLocal Local, IrLambda Lambda)> Members, bool IsNamed, Form Form) {

    /// <summary>Whether a variable holds one of the functions.</summary>
    /// <param name="local">The variable.</param>
    public bool Has(IrLocal? local) => this.Members.Any(member => member.Local == local);

  }

  /// <summary>Finds the functions of a function, those in its closures included.</summary>
  /// <param name="function">The function.</param>
  public static CppRecursiveFunctions Of(IrFunction function) {
    var lambdas = IrTree.Nodes(function.Body).OfType<IrLambda>().ToList();
    if (lambdas.Count == 0)
      return new();

    // Variables of two blocks are equal where their names and types are: all of them are written one way.
    var all = Uses(function.Body).CountBy(local => local).ToDictionary();
    HashSet<IrLocal> cells = [.. function.Parameters, .. lambdas.SelectMany(lambda => lambda.Parameters), .. IrReferences.Bound(function)];
    var blocks = IrClosures.Within(function.Body).SelectMany(statement => statement is IrBlock block ? [block] : IrTree.Blocks(statement)).ToList();
    var values = new HashSet<IrLocal>();
    while (true) {
      var found = new List<(IrBlock Block, int At, Group Functions)>();
      var held = new Dictionary<IrLocal, int>();
      var before = cells.Count + values.Count;
      foreach (var block in blocks)
        Add(block, found, held, cells, values);

      var uses = new Dictionary<IrLocal, int>(all);
      foreach (var (block, _, functions) in found)
        foreach (var (local, count) in Uses(block).Where(functions.Has).CountBy(local => local))
          uses[local] -= count;

      var members = found.SelectMany(item => item.Functions.Members.Select(member => (member.Local, item.Functions.Form))).ToList();
      cells.UnionWith(members.Select(member => member.Local).Where(local => uses[local] != 0));
      cells.UnionWith(members.Distinct().CountBy(member => member.Local).Where(forms => forms.Value > 1).Select(forms => forms.Key));
      // What one function is decides where those it calls may stand.
      if (cells.Count + values.Count == before)
        return new(found);
    }
  }

  private CppRecursiveFunctions(IEnumerable<(IrBlock Block, int At, Group Functions)> found) : this() {
    foreach (var (block, at, functions) in found) {
      if (functions.Form == Form.Value) {
        this._held.Add(functions.Members[0].Local);
        continue;
      }

      this.Enter(functions);
      if (!this._places.TryGetValue(block.Statements[at], out var groups))
        this._places[block.Statements[at]] = groups = [];
      groups.Add(functions);
    }
  }

  /// <summary>No functions.</summary>
  public CppRecursiveFunctions() { }

  /// <summary>The functions a variable is one of, or <see langword="null"/>.</summary>
  /// <param name="local">The variable.</param>
  public Group? Of(IrLocal local) => this._groups.GetValueOrDefault(local);

  /// <summary>Whether a variable holds a <c>std::function</c> that has its value, the only one, before every call.</summary>
  /// <param name="local">The variable.</param>
  public bool IsAlwaysSet(IrLocal local) => this._held.Contains(local);

  /// <summary>The functions written in front of a statement, those another one calls first.</summary>
  /// <param name="statement">The statement.</param>
  public IReadOnlyList<Group> Before(IrStmt statement) => this._places.TryGetValue(statement, out var groups) ? groups : [];

  /// <summary>Takes functions for what their variables name from here on: a block beside theirs may have equal ones.</summary>
  /// <param name="functions">The functions.</param>
  public void Enter(Group functions) {
    foreach (var (local, _) in functions.Members)
      this._groups[local] = functions;
  }

  /// <summary>Whether a statement only declares or assigns one of the functions, which are written at a place of their own.</summary>
  /// <param name="statement">The statement.</param>
  public bool Holds(IrStmt statement) => HeldBy(statement) is { } local && this._groups.ContainsKey(local);

  /// <summary>Adds the functions of a block, one behind those it calls.</summary>
  /// <param name="block">The block.</param>
  /// <param name="found">The functions found.</param>
  /// <param name="held">How many variables each closure holds.</param>
  /// <param name="cells">The variables that are no such function; those that turn out to be none are added.</param>
  /// <param name="values">The functions that are values too; those that turn out to be are added.</param>
  private static void Add(IrBlock block, List<(IrBlock Block, int At, Group Functions)> found, Dictionary<IrLocal, int> held, HashSet<IrLocal> cells, HashSet<IrLocal> values) {
    var statements = block.Statements;
    var functions = Functions(block);
    if (functions.Count == 0)
      return;

    var reached = functions.Keys.ToDictionary(local => local, local => Reached(local, functions));
    var places = new Dictionary<IrLocal, int>();
    var valued = IrTree.Nodes(block).OfType<IrLocalRef>().CountBy(reference => reference.Local).ToDictionary();
    foreach (var call in IrTree.Nodes(block).OfType<IrInvoke>())
      if (call.Callee is IrLocalRef { Local: var callee })
        --valued[callee];

    // Of two groups the one that reaches fewer functions cannot call the other one, nor can one that reaches itself call one that reaches as many.
    foreach (var first in functions.Keys.OrderBy(local => reached[local].Count).ThenByDescending(local => reached[local].Contains(local))) {
      var callsItself = reached[first].Contains(first);
      var members = functions.Keys.Where(other => other == first || (reached[first].Contains(other) && reached[other].Contains(first))).ToHashSet();
      if (places.ContainsKey(first) || members.Overlaps(cells))
        continue;

      var holds = members.SelectMany(member => functions[member].Lambda.Captures).Distinct().Where(captured => !members.Contains(captured)).Sum(captured => held.GetValueOrDefault(captured, 1));
      var form = callsItself ? Form.GivenItself : valued.GetValueOrDefault(first) == 0 && holds <= MostHeld ? Form.Called : Form.Value;
      if (form == Form.Value)
        values.Add(first);
      if (PlaceOf() is not { } place) {
        cells.UnionWith(members);
        continue;
      }

      foreach (var member in members)
        (places[member], held[member]) = (place, form == Form.Value ? 1 : holds);
      var isNamed = statements.Where(statement => HeldBy(statement) is not { } local || !members.Contains(local)).SelectMany(IrClosures.Named).Any(members.Contains);
      found.Add((block, place, new([.. functions.Where(function => members.Contains(function.Key)).Select(function => (function.Key, function.Value.Lambda))], isNamed, form)));

      // The statement the functions stand in front of: their last assignment, or that of a function they call, where
      // nothing uses one before it; else the first that does, where nothing runs and nothing they capture is declared
      // up to that assignment. There is none where one may be called before it has a value.
      int? PlaceOf() {
        var last = members.Max(member => functions[member].At);
        var ready = members.SelectMany(member => reached[member]).Select(called => places.GetValueOrDefault(called)).Append(last).Max();
        var at = Enumerable.Range(0, ready).FirstOrDefault(i => !IsPlaced(statements[i]) && Names(statements[i]), ready);
        if (at == ready)
          return ready;

        var between = statements.Skip(at).Take(last - at).ToList();
        var captured = members.SelectMany(member => functions[member].Lambda.Captures).ToHashSet();
        return between.All(IsQuiet) && !between.OfType<IrDeclare>().Any(declare => captured.Contains(declare.Local)) ? at : null;
      }

      // Whether a statement only declares a variable or makes a function that stands where its first use needs it.
      bool IsPlaced(IrStmt statement) => statement is IrDeclare { Initializer: null or IrNull }
        || (HeldBy(statement) is { } local && functions.ContainsKey(local) && (members.Contains(local) || !(cells.Contains(local) || values.Contains(local))));

      // Whether a statement names one of the functions, or another one of the block that calls them.
      bool Names(IrStmt statement) => IrClosures.Named(statement).Any(local => members.Contains(local) || (reached.TryGetValue(local, out var called) && called.Overlaps(members)));
    }
  }

  /// <summary>The variables of a block that are given one function, where they are declared or once behind it.</summary>
  private static Dictionary<IrLocal, (int At, IrLambda Lambda)> Functions(IrBlock block) {
    var functions = new Dictionary<IrLocal, (int At, IrLambda Lambda)>();
    var declared = block.Statements.OfType<IrDeclare>().Where(declare => declare.Local.Type.IsFunction).ToLookup(declare => declare.Local, declare => declare.Initializer);
    if (declared.Count == 0)
      return functions;

    var assigned = IrClosures.Within(block).OfType<IrAssign>().Select(assign => assign.Local)
      .Concat(IrTree.Nodes(block).OfType<IrBind>().Select(bind => bind.Local)).CountBy(local => local).ToDictionary();
    for (var i = 0; i < block.Statements.Count; ++i)
      if (block.Statements[i] switch {
        IrAssign { Local: var local, Value: IrLambda lambda } when assigned[local] == 1 && declared[local].ToList() is [null or IrNull] => (local, lambda),
        IrDeclare { Local: var local, Initializer: IrLambda lambda } when !assigned.ContainsKey(local) && declared[local].Count() == 1 => (local, lambda),
        _ => ((IrLocal Local, IrLambda Lambda)?)null
      } is { } function)
        functions[function.Local] = (i, function.Lambda);

    return functions;
  }

  private static IrLocal? HeldBy(IrStmt statement) => statement switch {
    IrDeclare declare => declare.Local,
    IrAssign assign => assign.Local,
    _ => null
  };

  /// <summary>Every variable a block gives a value, reads or hands to a closure's body, once for each time.</summary>
  private static IEnumerable<IrLocal> Uses(IrBlock block)
    => IrClosures.Within(block).Select(HeldBy).OfType<IrLocal>().Concat(IrTree.Nodes(block).OfType<IrLocalRef>().Select(reference => reference.Local));

  /// <summary>The functions of a block a function names, itself or through others.</summary>
  private static HashSet<IrLocal> Reached(IrLocal from, Dictionary<IrLocal, (int At, IrLambda Lambda)> functions) {
    var reached = new HashSet<IrLocal>();
    var open = new Stack<IrLocal>([from]);
    while (open.TryPop(out var local))
      foreach (var next in functions[local].Lambda.Captures)
        if (functions.ContainsKey(next) && reached.Add(next))
          open.Push(next);

    return reached;
  }

  /// <summary>Whether a statement runs nothing: it declares a variable, or makes a closure.</summary>
  private static bool IsQuiet(IrStmt statement) => statement is IrDeclare { Initializer: null or IrNull or IrConst or IrLambda } or IrAssign { Value: IrLambda };

}
