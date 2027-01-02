using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The local functions of a function that call themselves, alone or through each other (#4952). One that captured the
/// variable it is held in would own itself, and nothing it captures would ever be freed. C++ writes each as a closure
/// that is given the functions it calls with every call, <c>fib(fib, n)</c>, and captures none of them.
/// </summary>
internal sealed class CppRecursiveFunctions {

  private readonly Dictionary<IrLocal, Group> _groups = [];

  private readonly Dictionary<IrStmt, List<Group>> _places = new(ReferenceEqualityComparer.Instance);

  /// <summary>Functions that reach each other through what they capture.</summary>
  /// <param name="Members">The variables with their functions, in the order they are assigned.</param>
  /// <param name="IsNamed">Whether anything but the functions themselves names one of them.</param>
  public sealed record Group(IReadOnlyList<(IrLocal Local, IrLambda Lambda)> Members, bool IsNamed) {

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

    var found = new List<(IrBlock Block, int At, Group Functions)>();
    foreach (var block in IrClosures.Within(function.Body).SelectMany(statement => statement is IrBlock block ? [block] : IrTree.Blocks(statement)))
      Add(block, found);

    // Variables of two blocks are equal where their names and types are: all of them are written one way.
    var uses = Uses(function.Body).CountBy(local => local).ToDictionary();
    foreach (var (block, _, functions) in found)
      foreach (var (local, count) in Uses(block).Where(functions.Has).CountBy(local => local))
        uses[local] -= count;

    HashSet<IrLocal> others = [.. uses.Where(use => use.Value != 0).Select(use => use.Key), .. function.Parameters, .. lambdas.SelectMany(lambda => lambda.Parameters), .. IrReferences.Bound(function)];
    while (found.RemoveAll(item => IsOneOf(item.Functions)) > 0) { }

    return new(found);

    bool IsOneOf(Group functions) {
      if (!functions.Members.Any(member => others.Contains(member.Local)))
        return false;

      others.UnionWith(functions.Members.Select(member => member.Local));
      return true;
    }
  }

  private CppRecursiveFunctions(IEnumerable<(IrBlock Block, int At, Group Functions)> found) : this() {
    foreach (var (block, at, functions) in found) {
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
  private static void Add(IrBlock block, List<(IrBlock Block, int At, Group Functions)> found) {
    var statements = block.Statements;
    var declared = statements.OfType<IrDeclare>().Where(declare => declare is { Local.Type.IsFunction: true, Initializer: null or IrNull }).Select(declare => declare.Local).ToHashSet();
    if (declared.Count == 0)
      return;

    var assigned = IrClosures.Within(block).OfType<IrAssign>().Select(assign => assign.Local)
      .Concat(IrTree.Nodes(block).OfType<IrBind>().Select(bind => bind.Local)).CountBy(local => local).ToDictionary();
    var functions = new Dictionary<IrLocal, (int At, IrLambda Lambda)>();
    for (var i = 0; i < statements.Count; ++i)
      if (statements[i] is IrAssign { Local: var local, Value: IrLambda lambda } && declared.Contains(local) && assigned[local] == 1)
        functions[local] = (i, lambda);

    var reached = functions.Keys.ToDictionary(local => local, local => Reached(local, functions));
    var open = functions.Keys.Where(local => reached[local].Contains(local)).ToList();
    // Of two groups the one that reaches fewer functions cannot call the other one.
    foreach (var first in open.OrderBy(local => reached[local].Count)) {
      var members = open.Where(other => reached[first].Contains(other) && reached[other].Contains(first)).ToHashSet();
      if (members.Any(member => found.Any(item => ReferenceEquals(item.Block, block) && item.Functions.Has(member))) || PlaceOf() is not { } place)
        continue;

      var isNamed = statements.Where(statement => HeldBy(statement) is not { } local || !members.Contains(local)).SelectMany(IrClosures.Named).Any(members.Contains);
      found.Add((block, place, new([.. functions.Where(function => members.Contains(function.Key)).Select(function => (function.Key, function.Value.Lambda))], isNamed)));

      // The statement the functions stand in front of: the first that names one, where up to the last assignment nothing
      // runs and nothing they capture is declared, else that assignment, where nothing names one before it. There is none
      // where one may be called before it has a value.
      int? PlaceOf() {
        var last = members.Max(member => functions[member].At);
        var at = Enumerable.Range(0, last + 1).First(i => statements[i] is not IrDeclare { Initializer: null or IrNull } && Names(statements[i]));
        var between = statements.Skip(at).Take(last - at).ToList();
        var captured = members.SelectMany(member => functions[member].Lambda.Captures).ToHashSet();
        if (between.All(IsQuiet) && !between.OfType<IrDeclare>().Any(declare => captured.Contains(declare.Local)))
          return at;

        return between.All(statement => HeldBy(statement) is { } local && members.Contains(local) || !Names(statement)) ? last : null;
      }

      // Whether a statement names one of the functions, or another one of the block that calls them.
      bool Names(IrStmt statement) => IrClosures.Named(statement).Any(local => members.Contains(local) || (reached.TryGetValue(local, out var called) && called.Overlaps(members)));
    }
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
