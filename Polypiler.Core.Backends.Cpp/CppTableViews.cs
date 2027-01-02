using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The parameters and the variables that only look into tables (#4536): each value they are given is a table
/// (<see cref="CppTables"/>), a row of one, another such place or a choice between those, and each use of them reads an
/// element, a word of its bytes or the length, makes a read-only view, or gives them to another such place. They are the largest set with this
/// property. Such a place is a read-only view, a <c>std::span&lt;const T&gt;</c>, so what it is given stays a constant,
/// which outlives every view. A variable that is one table of the module and nothing else is no place of its own at all.
/// </summary>
internal sealed class CppTableViews {

  private readonly record struct Place(string Function, IrLocal Local);

  /// <summary>What the statements of a function do with its variables.</summary>
  private sealed record Body(IrFunction Function, CppTables.Uses Uses, ILookup<IrLocal, IrDeclare> Declared, IReadOnlySet<IrLocal> Assigned, IReadOnlySet<IrLocal> Hidden);

  private readonly IrModule _module;
  private readonly CppRowReferences _rows;
  private readonly Dictionary<string, Body> _bodies;
  private readonly HashSet<object> _fields;
  private readonly IReadOnlyList<IrGlobal> _replaced;

  /// <summary>The places found so far, and at last those that are views.</summary>
  private readonly HashSet<Place> _places = [];

  /// <summary>Each value a place is given, with the function it is written in.</summary>
  private readonly ILookup<Place, (string Function, IrExpr Value)> _given;

  /// <summary>The variables that are one table of the module, by what they name.</summary>
  private readonly Dictionary<Place, IrExpr> _names = [];

  /// <summary>The uses of the module and of each function, those that give a table to a place counted as reads.</summary>
  private CppTables.Uses _ofModule = null!;
  private Dictionary<string, CppTables.Uses> _ofFunctions = [];

  /// <summary>Finds the places of a module.</summary>
  /// <param name="module">The module, its views read-only where they are only read.</param>
  public CppTableViews(IrModule module) {
    (this._module, this._rows, this._replaced) = (module, new(module), CppTables.Replaced(module));
    this._fields = module.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields).ToHashSet<object>(ReferenceEqualityComparer.Instance);
    this._bodies = module.Functions.ToDictionary(function => function.Name, BodyOf);
    var known = Called(module);

    // A word outside of a view is another exception than one outside of an array.
    var keepsWords = CppExceptions.TellsRangesApart(module);
    foreach (var body in this._bodies.Values.Where(body => !body.Function.IsAsync && !IrSequences.IsIterator(body.Function))) {
      var parameters = known.Contains(body.Function.Name) ? body.Function.Parameters : [];
      var unviewed = IrTree.Nodes(body.Function.Body).Select(node => CopiedOrKept(node) ?? (keepsWords && node is IrIntrinsic { Op: IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig } word ? word.Arguments[0] : null)).OfType<IrLocalRef>().Select(reference => reference.Local).ToHashSet();
      this._places.UnionWith(parameters.Concat(body.Declared.Select(declares => declares.Key))
        .Where(local => IsLookedInto(local) && !body.Hidden.Contains(local) && !unviewed.Contains(local)).Select(local => new Place(body.Function.Name, local)));
    }

    this._given = module.Functions.SelectMany(this.Given).Where(given => this._places.Contains(given.Place)).ToLookup(given => given.Place, given => (given.Function, given.Value));
    do
      this.Count();
    while (this._places.RemoveWhere(place => !this.IsView(place)) > 0);

    this.LeaveRows();
    foreach (var place in this._places)
      if (this._bodies[place.Function] is var body && !body.Function.Parameters.Contains(place.Local) && !body.Assigned.Contains(place.Local)
        && body.Declared[place.Local].ToList() is [{ Initializer: IrGlobalRef } declare])
        this._names[place] = declare.Initializer!;
  }

  /// <summary>The functions nothing but calls of the module reaches: none that is a value, as a method bound to its object is.</summary>
  /// <param name="module">The module.</param>
  public static HashSet<string> Called(IrModule module) => [.. CppWordFacts.Internal(module).Keys.Except(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrBoundMethod>().Select(bound => bound.Method.Function))];

  /// <summary>Whether a parameter of a function is a view.</summary>
  /// <param name="function">The name of the function.</param>
  public bool Takes(string function) => this._bodies[function].Function.Parameters.Any(parameter => this._places.Contains(new(function, parameter)));

  /// <summary>The module with its views; itself where it has none.</summary>
  public IrModule Run() => this._places.Count == 0 ? this._module : this._module with { Functions = [.. this._module.Functions.Select(function => new Rewriter(this, function).Run())] };

  /// <summary>Whether a variable may be a view: it holds an array or a list of numbers itself.</summary>
  /// <param name="local">The variable.</param>
  public static bool IsLookedInto(IrLocal local) => local is { IsReference: false, Type: { IsArray: true } or { IsList: true } } && local.Type.Element!.IsNumeric;

  /// <summary>What a value is one of: the branches of a choice, or the value itself.</summary>
  /// <param name="value">The value.</param>
  public static IEnumerable<IrExpr> Choices(IrExpr? value) => value switch {
    null => [],
    IrConditional choice => Choices(choice.WhenTrue).Concat(Choices(choice.WhenFalse)),
    _ => [value]
  };

  private static Body BodyOf(IrFunction function) {
    var statements = CppTables.Statements(function.Body).ToList();
    var uses = new CppTables.Uses();
    uses.Add(IrTree.Nodes(function.Body));
    uses.AddUnread(function);
    return new(function, uses, statements.OfType<IrDeclare>().ToLookup(declare => declare.Local), statements.OfType<IrAssign>().Select(assign => assign.Local).ToHashSet(), CppWordFacts.Hidden(function));
  }

  /// <summary>What an operation copies by its indices or keeps, which a view of the stack is not for: <see cref="CppTables"/> counts both as reads.</summary>
  private static IrExpr? CopiedOrKept(IrExpr node) => node is IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } or IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type.IsMemory: true } ? ((IrIntrinsic)node).Arguments[0] : null;

  /// <summary>The values a function gives its variables and the parameters of what it calls.</summary>
  private IEnumerable<(Place Place, string Function, IrExpr Value)> Given(IrFunction function) {
    foreach (var statement in CppTables.Statements(function.Body))
      if (statement is IrDeclare { Local: var declared, Initializer: var first })
        yield return (new(function.Name, declared), function.Name, first ?? new IrNull(declared.Type));
      else if (statement is IrAssign { Local: var assigned, Value: var next })
        yield return (new(function.Name, assigned), function.Name, next);

    foreach (var call in IrTree.Nodes(function.Body))
      foreach (var (parameter, argument) in Passed(call, this._bodies))
        yield return (parameter, function.Name, argument);
  }

  private static IEnumerable<(Place Parameter, IrExpr Argument)> Passed(IrExpr call, IReadOnlyDictionary<string, Body> bodies)
    => CppWordFacts.Callee(call) is { } name && bodies.TryGetValue(name, out var called) ? called.Function.Parameters.Skip(First(call)).Zip(Arguments(call), (parameter, argument) => (new Place(name, parameter), argument)) : [];

  /// <summary>The arguments of a call, the object of a method aside.</summary>
  internal static IReadOnlyList<IrExpr> Arguments(IrExpr call) => call is IrMethodCall method ? method.Arguments : ((IrCall)call).Arguments;

  /// <summary>How many parameters stand in front of the arguments of a call: the object of a method.</summary>
  internal static int First(IrExpr call) => call is IrMethodCall { Target: not null } ? 1 : 0;

  /// <summary>Counts the uses again, as the places left are.</summary>
  private void Count() {
    this._ofModule = new();
    foreach (var global in this._module.Globals)
      if (global.Initializer is { } initializer)
        this._ofModule.Add(IrTree.Nodes(initializer));
    this._ofModule.AddReplaced(this._replaced);
    this._ofFunctions = this._bodies.ToDictionary(body => body.Key, body => new CppTables.Uses(body.Value.Uses));
    foreach (var body in this._bodies.Values)
      this._ofModule.Add(body.Uses);
    this._ofModule.AddCopies(this._fields);
    foreach (var (function, value) in this._places.SelectMany(place => this._given[place]))
      foreach (var chosen in Choices(value))
        this.Read(function, chosen);

    foreach (var body in this._bodies.Values)
      foreach (var list in body.Declared.Where(declares => IsList(body, declares.Key)).SelectMany(declares => declares).Select(declare => declare.Initializer))
        if (CppTableNames.Rows(list) is not null)
          this._ofModule.AddReads(list!);

    // What a variable that is a reference to a row (#4532) reads is known before the row it is in is counted.
    foreach (var body in this._bodies.Values)
      foreach (var local in body.Declared.Select(declares => declares.Key).Reverse())
        if (!this._places.Contains(new(body.Function.Name, local)) && this._rows.Of(body.Function.Name, local) is { } row && this._ofFunctions[body.Function.Name].OnlyRead(local))
          this.Read(body.Function.Name, row);
  }

  private void Read(string function, IrExpr value) {
    this._ofModule.AddRead(value);
    this._ofFunctions[function].AddRead(value);
  }

  private bool IsView(Place place) => this._ofFunctions[place.Function].OnlyRead(place.Local) && this._given[place].Any()
    && this._given[place].All(given => Choices(given.Value).All(value => this.IsTable(given.Function, value)));

  /// <summary>Whether a value is a table, a row of one or a place that is a view of one.</summary>
  private bool IsTable(string function, IrExpr value) => value switch {
    IrGlobalRef { Global: var global } => !this._fields.Contains(global) && CppTables.Lengths(global.Initializer) is not null && this._ofModule.OnlyRead(global),
    IrLocalRef { Local: var local } => this._places.Contains(new(function, local)) || this.IsTable(this._bodies[function], local),
    _ => CppTables.HolderOf(value) is { } holder && this.IsTable(function, holder)
  };

  /// <summary>Whether a variable is a table itself, or a reference to a row of one.</summary>
  private bool IsTable(Body body, IrLocal local) => this._ofFunctions[body.Function.Name].OnlyRead(local) && !body.Hidden.Contains(local) && !body.Assigned.Contains(local)
    && (this._rows.Of(body.Function.Name, local) is { } row
      ? this.IsTable(body.Function.Name, row)
      : IsList(body, local));

  /// <summary>Whether a variable is only ever declared as a list of numbers or rows the source writes down, or of tables of the module (#4807), and only read.</summary>
  private static bool IsList(Body body, IrLocal local) => !body.Hidden.Contains(local) && !body.Assigned.Contains(local)
    && body.Declared[local].Any() && body.Declared[local].All(declare => CppTables.ListLengths(declare.Initializer) is not null);

  /// <summary>
  /// A variable that is a reference to a row stays one where no other place is given it: a reference knows the length of the
  /// row. One that is a whole table of the module needs no name of its own (<see cref="_names"/>).
  /// </summary>
  private void LeaveRows() {
    HashSet<Place> passed;
    do
      passed = [.. this._places.SelectMany(place => this._given[place]).SelectMany(given => Choices(given.Value).OfType<IrLocalRef>().Select(value => new Place(given.Function, value.Local)))];
    while (this._places.RemoveWhere(place => !passed.Contains(place) && this._rows.Of(place.Function, place.Local) is not (null or IrGlobalRef)) > 0);
  }

  /// <summary>Writes a function with its views.</summary>
  private sealed class Rewriter(CppTableViews found, IrFunction function) : CppMapper {

    public IrFunction Run() => function with {
      Parameters = [.. function.Parameters.Select(this.Local)],
      Locals = [.. function.Locals.Where(local => !this.IsName(local)).Select(this.Local)],
      Body = this.Block(function.Body)
    };

    private bool IsName(IrLocal local) => found._names.ContainsKey(new(function.Name, local));

    private bool IsView(IrLocal local) => found._places.Contains(new(function.Name, local)) && !this.IsName(local);

    private IrLocal Local(IrLocal local) => this.IsView(local) ? local with { Type = IrType.ReadOnlySpan(local.Type.Element!) } : local;

    protected override IrBlock Block(IrBlock block)
      => base.Block(block.Statements.Any(this.IsNaming) ? block with { Statements = [.. block.Statements.Where(statement => !this.IsNaming(statement))] } : block);

    /// <summary>Whether a statement only gives a table a second name.</summary>
    private bool IsNaming(IrStmt statement) => statement is IrDeclare { Local: var local } && this.IsName(local);

    protected override IrStmt Statement(IrStmt statement) => statement switch {
      IrDeclare { Local: var local, Initializer: { } first } declare when this.IsView(local) => declare with { Local = this.Local(local), Initializer = this.Viewed(first) },
      IrAssign { Local: var local } assign when this.IsView(local) => assign with { Local = this.Local(local), Value = this.Viewed(assign.Value) },
      _ => base.Statement(statement)
    };

    protected override IrExpr Value(IrExpr expression) {
      switch (expression) {
        // The writer knows an expression by its node: each name of the table is one of its own.
        case IrLocalRef { Local: var local } when found._names.TryGetValue(new(function.Name, local), out var table):
          return table with { Origins = expression.Origins };
        case IrLocalRef { Local: var local } when this.IsView(local):
          return new IrLocalRef(this.Local(local)) { Origins = expression.Origins };
        case IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [IrLocalRef { Local: var local }] } when this.IsView(local):
          return new IrLocalRef(this.Local(local)) { Origins = expression.Origins };
        // The list a word is read from is named in a copy (CppWordCalls), a view itself.
        case IrIntrinsic { Op: IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig, Arguments: [IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [IrLocalRef { Local: var local } list] }, var index] } load when this.IsView(local):
          return load with { Arguments = [this.Value(list), this.Value(index)] };
      }

      if (CppWordFacts.Callee(expression) is null)
        return this.Inside(expression);

      var arguments = Passed(expression, found._bodies).Select(passed => found._places.Contains(passed.Parameter) ? this.Viewed(passed.Argument) : this.Value(passed.Argument)).ToList();
      return expression switch {
        IrMethodCall method when arguments.Count > 0 => method with { Target = method.Target is { } target ? this.Value(target) : null, Arguments = arguments },
        IrCall call when arguments.Count > 0 => call with { Arguments = arguments },
        _ => this.Inside(expression)
      };
    }

    /// <summary>A value as a view of the table it is.</summary>
    private IrExpr Viewed(IrExpr value) => value switch {
      IrConditional choice => new IrConditional(this.Value(choice.Condition), this.Viewed(choice.WhenTrue), this.Viewed(choice.WhenFalse)) { Origins = choice.Origins },
      IrLocalRef { Local: var local } when this.IsView(local) => this.Value(value),
      _ => new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(value.Type.Element!), [this.Value(value)]) { Origins = value.Origins }
    };

  }

}
