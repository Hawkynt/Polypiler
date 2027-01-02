using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The writes to lists at an index that is known to be inside (#3495). A write of JavaScript appends at the length,
/// so it comes as a test of the index with an append on one side; behind a read or a write of the element, or a
/// comparison of the index with the length, the append never runs and the write stands alone. So it does in a list made with
/// more elements than the index can get to: <c>new Array(4)</c> in a loop to 4 (#4211), and <c>new Array(n)</c> in one
/// to <c>n</c> (#4212); a function of the module that makes the list, and appends to it, tell as much (#4218). What is known
/// goes where a variable, field or global it names is written, or a list of the type may get shorter, here or in a function that
/// is called. A loop starts without what it changes itself, but for a variable that only gets smaller, so one walk is enough. A variable a closure captures
/// or a reference is bound to is never known.
/// </summary>
internal sealed partial class CppListStores {

  /// <summary>The largest index, in nodes, that is remembered.</summary>
  private const int LargestIndex = 12;

  /// <summary>Where a list, an array, a view or a text is held: a variable, a field of the object a variable holds, a global, or an array the module never gives another one. A field counts by its name, so that a hidden one is written with the one that hides it.</summary>
  private sealed record Place(IrType List, IrLocal? Local, string? Field, string? Global, string? Constant = null);

  /// <summary>What code may change of what is known.</summary>
  private sealed class Changes {

    /// <summary>Whether nothing is known of the code.</summary>
    public bool Everything { get; set; }

    /// <summary>The variables of the function that runs the code.</summary>
    public HashSet<IrLocal> Locals { get; } = [];

    public HashSet<string> Fields { get; } = new(StringComparer.Ordinal);

    public HashSet<string> Globals { get; } = new(StringComparer.Ordinal);

    /// <summary>The types of the lists that may get shorter; two places may hold one list.</summary>
    public HashSet<IrType> Shortened { get; } = [];

    /// <summary>The types of the lists that may get longer, which only a number that counts one can tell.</summary>
    public HashSet<IrType> Lengthened { get; } = [];

    public bool IsNone => !this.Everything && this.Locals.Count + this.Fields.Count + this.Globals.Count + this.Shortened.Count == 0;

    public bool Writes(Place place) => (place.Local is { } local && this.Locals.Contains(local))
      || (place.Field is { } field && (this.Everything || this.Fields.Contains(field)))
      || (place.Global is { } global && (this.Everything || this.Globals.Contains(global)));

    public bool Writes(IrExpr index) => this.Locals.Count > 0 && IrTree.Nodes(index).Any(node => node is IrLocalRef { Local: var local } && this.Locals.Contains(local));

    public bool Writes(CppLengthTerm term) => term.Reads.Any(read => read switch {
      IrLocalRef { Local: var local } => this.Locals.Contains(local),
      IrFieldLoad { Field.Name: var field } => this.Everything || this.Fields.Contains(field),
      IrGlobalRef { Global.Name: var global } => this.Everything || this.Globals.Contains(global),
      _ => this.Everything || this.Shortened.Contains(TypeOf(read)) || this.Lengthened.Contains(TypeOf(read))
    });

    private static IrType TypeOf(IrExpr count) => ((IrCollection)count).Arguments[0].Type;

  }

  /// <summary>What is known at a point of a function; what a path that ends knew counts nowhere.</summary>
  private sealed class State {

    /// <summary>The lists and the indexes below their length.</summary>
    public HashSet<(Place List, IrExpr Index)> Inside { get; init; } = [];

    /// <summary>The places the lists in variables were taken from.</summary>
    public Dictionary<IrLocal, Place> Lists { get; init; } = [];

    /// <summary>The expressions the indexes in variables were made from.</summary>
    public Dictionary<IrLocal, IrExpr> Indexes { get; init; } = [];

    /// <summary>The least number of elements of the lists that were made with a known one.</summary>
    public Dictionary<Place, int> Least { get; init; } = [];

    /// <summary>The numbers of elements lists were made with, as they were computed.</summary>
    public Dictionary<Place, CppLengthTerm> Made { get; init; } = [];

    /// <summary>The numbers that are below others.</summary>
    public HashSet<(CppLengthTerm Less, CppLengthTerm Than)> Below { get; init; } = [];

    /// <summary>The indexes that are from 0 on and below a length; only where the elements are asked for (#4522), as the next two.</summary>
    public HashSet<(Place List, IrExpr Index)> Tested { get; init; } = [];

    /// <summary>The same by the accesses of the statement that is looked at, which hold behind it.</summary>
    public HashSet<(Place List, IrExpr Index)> Pending { get; init; } = [];

    /// <summary>The numbers in variables that are not above the length of a list or an array.</summary>
    public HashSet<(IrLocal Number, Place List)> NotAbove { get; init; } = [];

    public bool IsDead { get; init; }

    public State Copy(bool isDead = false) => new() { Inside = [.. this.Inside], Lists = new(this.Lists), Indexes = new(this.Indexes), Least = new(this.Least), Made = new(this.Made), Below = [.. this.Below], Tested = [.. this.Tested], Pending = [.. this.Pending], NotAbove = [.. this.NotAbove], IsDead = this.IsDead || isDead };

    /// <summary>What two paths that meet both know.</summary>
    public State Meet(State other) => this.IsDead ? other : other.IsDead ? this
      : new() {
        Inside = [.. this.Inside.Intersect(other.Inside)], Lists = new(this.Lists.Intersect(other.Lists)), Indexes = new(this.Indexes.Intersect(other.Indexes)),
        Least = this.Least.Where(pair => other.Least.ContainsKey(pair.Key)).ToDictionary(pair => pair.Key, pair => Math.Min(pair.Value, other.Least[pair.Key])),
        Made = new(this.Made.Intersect(other.Made)), Below = [.. this.Below.Intersect(other.Below)],
        Tested = [.. this.Tested.Intersect(other.Tested)], Pending = [.. this.Pending.Intersect(other.Pending)], NotAbove = [.. this.NotAbove.Intersect(other.NotAbove)]
      };

    /// <summary>Whether the length of a list may be another one behind a change: an array, a view and a text keep theirs, and nobody else writes the variable one is in; a table is never another one.</summary>
    public static bool IsGone(Place list, Changes changes) => (changes.Everything && list is not ({ Constant: not null } or { List: { IsArray: true } or { IsView: true } or { IsString: true }, Local.IsReference: false })) || changes.Shortened.Contains(list.List) || changes.Writes(list);

    public void Forget(Changes changes) {
      bool IsGone(Place list) => State.IsGone(list, changes);

      foreach (var known in new[] { this.Inside, this.Tested, this.Pending })
        known.RemoveWhere(index => IsGone(index.List) || changes.Writes(index.Index));
      this.NotAbove.RemoveWhere(known => IsGone(known.List) || changes.Locals.Contains(known.Number));
      foreach (var list in this.Least.Keys.Where(IsGone).ToList())
        this.Least.Remove(list);

      foreach (var list in this.Made.Where(pair => IsGone(pair.Key) || changes.Writes(pair.Value)).Select(pair => pair.Key).ToList())
        this.Made.Remove(list);

      this.Below.RemoveWhere(known => changes.Writes(known.Less) || changes.Writes(known.Than));
      foreach (var local in this.Lists.Where(pair => changes.Locals.Contains(pair.Key) || changes.Writes(pair.Value)).Select(pair => pair.Key).ToList())
        this.Lists.Remove(local);

      foreach (var local in this.Indexes.Where(pair => changes.Locals.Contains(pair.Key) || changes.Writes(pair.Value)).Select(pair => pair.Key).ToList())
        this.Indexes.Remove(local);
    }

    /// <summary>Whether an index is below the length of a list; one constant is where a larger one is.</summary>
    public bool IsInside(Place list, IrExpr index) => this.Inside.Contains((list, index))
      || (index is IrConst { Value: var value } && this.Inside.Any(known => known.List == list && known.Index is IrConst { Value: var larger } && larger >= value));

  }

  /// <summary>The largest number of each index a condition compares with the length of a list.</summary>
  private sealed class Largest : CppRangeWalk {

    private readonly Dictionary<IrExpr, Int128> _numbers = new(ReferenceEqualityComparer.Instance);

    public Largest(IrModule module) => this.Walk(module, DefaultBudget);

    /// <summary>Whether an index is below a length wherever it stands, or by what it is made from.</summary>
    public bool IsBelow(IrExpr index, IrExpr made, int length)
      => (this._numbers.TryGetValue(index, out var most) && most < length) || RangeOf(made, null) is { IsEmpty: false, Max: var bound } && bound < length;

    protected override void Note(IrExpr node, FactState<ValueRange>? state) {
      if (node is not IrBinary { Op: >= IrBinaryOp.Equal } comparison)
        return;

      foreach (var (index, length) in new[] { (comparison.Left, comparison.Right), (comparison.Right, comparison.Left) })
        if (length is IrCollection { Op: IrCollectionOp.ListCount } && index.Type.IsInteger)
          this._numbers[index] = Int128.Max(RangeOf(index, state) is { IsEmpty: false, Max: var most } ? most : Int128.MaxValue, this._numbers.GetValueOrDefault(index, Int128.MinValue));
    }

  }

  private readonly Lazy<Largest> _largest;
  private readonly Lazy<Steps> _steps;
  private readonly HashSet<string> _hidden;
  private readonly Dictionary<string, IrFunction> _functions;
  private readonly List<IrMethod> _methods;
  private readonly Dictionary<string, Changes> _changes = new(StringComparer.Ordinal);

  /// <summary>The number of elements of the lists and arrays functions give back, in terms of their parameters; <see langword="null"/> where it is not known, as while the function is looked at.</summary>
  private readonly Dictionary<string, IrExpr?> _results = new(StringComparer.Ordinal);

  /// <summary>The numbers functions give back that do nothing but test them, in terms of their parameters, and whether each is a whole one.</summary>
  private readonly Dictionary<string, (IrExpr Number, bool IsWhole)?> _numbers = new(StringComparer.Ordinal);

  /// <summary>What the last walk found at each return: the least number of elements, or their number.</summary>
  private readonly List<(int Least, CppLengthTerm? Made)> _returned = [];
  private readonly HashSet<IrLocal> _folded = [];

  /// <summary>
  /// The appends behind a test of the index that are taken to never run. Where each is found to be so, by facts that hold up to
  /// the first one that would, they are; where one is not, the function is walked again without it.
  /// </summary>
  private readonly HashSet<IrExpr> _unrun = new(ReferenceEqualityComparer.Instance);

  /// <summary>The appends of the last walk that a test was dropped for, and those behind a test that stays.</summary>
  private readonly HashSet<IrExpr> _gone = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<IrExpr> _kept = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a number that counts the elements of a list is part of what is known of the function.</summary>
  private bool _counts;

  private HashSet<IrLocal> _captured = [];
  private HashSet<IrLocal> _assigned = [];
  private Dictionary<IrLocal, int> _reads = [];

  private CppListStores(IrModule module) {
    this._largest = new(() => new(module));
    this._steps = new(() => new(module));
    this._hidden = CppLengthTerm.Hidden(module);
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    this._methods = [.. module.Types.OfType<IrClassType>().SelectMany(type => type.Methods)];
  }

  /// <summary>A walk through another function of the module, which shares what is known of all of them.</summary>
  private CppListStores(CppListStores other)
    => (this._largest, this._steps, this._hidden, this._functions, this._methods, this._changes, this._results, this._numbers) = (other._largest, other._steps, other._hidden, other._functions, other._methods, other._changes, other._results, other._numbers);

  /// <summary>The module with the writes that are known to be inside as plain writes.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it writes to no list.</returns>
  public static IrModule Settle(IrModule module) {
    if (!module.Functions.Any(WritesLists))
      return module;

    var stores = new CppListStores(module);
    return module with { Functions = [.. module.Functions.Select(function => WritesLists(function) ? stores.Settle(function) : function)] };
  }

  private static bool WritesLists(IrFunction function) => IrTree.Nodes(function.Body).Any(node => node is IrCollection { Op: IrCollectionOp.ListSet });

  private IrFunction Settle(IrFunction function) {
    var nodes = IrTree.Nodes(function.Body).ToList();
    this._captured = [.. nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Captures), .. IrReferences.Bound(function)];
    this._assigned = [.. Statements(function.Body).OfType<IrAssign>().Select(assignment => assignment.Local)];
    this._reads = Reads(nodes);
    this._unrun.Clear();
    this._unrun.UnionWith(nodes.Select(BodyOf).OfType<IrBlock>().Prepend(function.Body).SelectMany(Statements).OfType<IrIf>().Select(AppendOf).OfType<IrExpr>());
    this._counts = false;
    IrBlock body;
    do {
      this._folded.Clear();
      this._gone.Clear();
      this._kept.Clear();
      this._returned.Clear();
      this._again.Clear();
      body = this.Block(function.Body, this.Entry(function), out _);
    } while (this._unrun.RemoveWhere(append => !this._gone.Contains(append) || this._kept.Contains(append)) > 0 && this._counts);

    this._unrun.Clear();
    return function with { Locals = [.. function.Locals.Where(local => !this._folded.Contains(local))], Body = body };
  }

  private static IrBlock? BodyOf(IrExpr node) => node is IrLambda lambda ? lambda.Body : null;

  /// <summary>The append of a write that is one where the index is the length.</summary>
  private static IrCollection? AppendOf(IrIf write) => write is {
    Condition: IrBinary { Op: IrBinaryOp.Equal }, Then.Statements: [IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd } append }]
  } ? append : null;

  private static Dictionary<IrLocal, int> Reads(IEnumerable<IrExpr> nodes) => nodes.OfType<IrLocalRef>().CountBy(read => read.Local).ToDictionary();

  /// <summary>Every statement of a block and of the blocks in it, those of its block values as well.</summary>
  private static IEnumerable<IrStmt> Statements(IrBlock body) => body.Statements.SelectMany(statement => statement is IrBlock block
    ? Statements(block)
    : IrTree.Expressions(statement).SelectMany(Bodies).Concat(IrTree.Blocks(statement)).SelectMany(Statements).Prepend(statement));

  private static IEnumerable<IrBlock> Bodies(IrExpr expression) {
    var inner = IrTree.Operands(expression).SelectMany(Bodies);
    return expression is IrBlockValue block ? inner.Prepend(block.Body) : inner;
  }

  /// <summary>The functions of the module an expression itself may run: the one it calls, the constructor, or every body a virtual call may select; none where that is not known.</summary>
  private IEnumerable<string> Reached(IrExpr node) => node switch {
    IrCall call => [call.Function],
    IrNew created => [created.Constructor.Function],
    IrMethodCall { Kind: IrMethodCallKind.Virtual } call => this._methods.Where(method => ReferenceEquals(method.Root, call.Method.Root)).Select(method => method.Function),
    IrMethodCall { Kind: not IrMethodCallKind.Interface } call => [call.Method.Function],
    _ => []
  };

  private Changes ChangesOf(IrExpr expression) => this.ChangesOf([new IrExprStmt(expression)]);

  private Changes ChangesOf(IReadOnlyList<IrStmt> statements) {
    var changes = new Changes();
    this.AddBody(new(statements), changes, function => this.AddCall(function, changes));
    return changes;
  }

  /// <summary>Adds what a function changes that is not its own: itself and every function it reaches.</summary>
  private void AddCall(string name, Changes changes) {
    if (!this._changes.TryGetValue(name, out var known)) {
      // What is taken of this function is nothing that holds for others.
      var unrun = this._unrun.ToList();
      this._unrun.Clear();
      known = this._changes[name] = new();
      var seen = new HashSet<string>(StringComparer.Ordinal) { name };
      var open = new Queue<string>(seen);
      while (open.TryDequeue(out var next))
        this.AddBody(this._functions[next].Body, known, callee => {
          if (seen.Add(callee))
            open.Enqueue(callee);
        });

      known.Locals.Clear();
      this._unrun.UnionWith(unrun);
    }

    changes.Everything |= known.Everything;
    changes.Fields.UnionWith(known.Fields);
    changes.Globals.UnionWith(known.Globals);
    changes.Shortened.UnionWith(known.Shortened);
    changes.Lengthened.UnionWith(known.Lengthened);
  }

  /// <summary>Adds what the statements of a block change, those of the blocks in it as well. The statements of a lambda run where it is called, which may change everything.</summary>
  private void AddBody(IrBlock body, Changes changes, Action<string> call) {
    foreach (var statement in Statements(body)) {
      switch (statement) {
        case IrDeclare declaration:
          changes.Locals.Add(declaration.Local);
          break;
        case IrAssign assignment:
          changes.Locals.Add(assignment.Local);
          break;
        case IrGlobalAssign assignment:
          changes.Globals.Add(assignment.Global.Name);
          break;
        case IrFieldStore store:
          changes.Fields.Add(store.Field.Name);
          break;
        case IrForEachCollection loop:
          changes.Locals.UnionWith(new[] { loop.Element, loop.Value }.OfType<IrLocal>());
          break;
        case IrForEachSequence or IrUsing or IrYield or IrYieldFrom or IrRefStore or IrWriteLine or IrAlternativeStmt:
          changes.Everything = true;
          break;
      }

      foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes))
        this.AddNode(node, changes, call);
    }
  }

  /// <summary>Adds what a node changes, its operands aside: everything, but for the kinds that are known to change less.</summary>
  private void AddNode(IrExpr node, Changes changes, Action<string> call) {
    switch (node) {
      case IrBind bind:
        changes.Locals.Add(bind.Local);
        break;
      case IrStep step:
        // Any other step is one of an element, which is no part of what is known.
        if (step.Target is IrLocalRef stepped)
          changes.Locals.Add(stepped.Local);
        else if (step.Target is IrGlobalRef { Global.Name: var counted })
          changes.Globals.Add(counted);

        break;
      case IrCollection operation:
        if (operation.Op is IrCollectionOp.ListRemoveAt or IrCollectionOp.ListRemoveLast or IrCollectionOp.ListClear)
          changes.Shortened.Add(operation.Arguments[0].Type);
        else if (operation.Op is IrCollectionOp.ListAdd or IrCollectionOp.ListInsert && !this._unrun.Contains(operation))
          changes.Lengthened.Add(operation.Arguments[0].Type);

        break;
      case IrNew created when IrExceptionClass.IsLibrary(created.Constructor):
      case IrCall initialized when IrExceptionClass.ConstructorOf(initialized.Function) is not null:
        break;
      case IrCall or IrNew or IrMethodCall: {
        var called = this.Reached(node).ToList();
        changes.Everything |= called.Count == 0;
        called.ForEach(call);
        break;
      }
      case IrConst or IrBigConst or IrStrConst or IrConstRef or IrLocalRef or IrGlobalRef or IrFunctionRef or IrLambda or IrNone or IrNull or IrStructDefault
        or IrUnary or IrBinary or IrConvert or IrConditional or IrArrayLoad or IrArrayLength or IrNewArray or IrIntrinsic or IrStructNew or IrFieldLoad or IrStructEquals
        or IrReferenceEquals or IrTypeTest or IrCast or IrAsCast or IrSome or IrIsNone or IrUnwrap or IrCoalesce or IrIsNull or IrThrowExpression or IrBlockValue
        or IrBoundMethod or IrRef or IrRefLoad or IrVariantOf or IrVariantTagOf or IrVariantValue or IrUnionOf or IrUnionTagOf or IrUnionValue:
        break;
      default:
        changes.Everything = true;
        break;
    }
  }

  /// <summary>The place an expression reads a list, an array, a view (#4589) or a text (#4863) from; <see langword="null"/> for any other expression.</summary>
  private Place? PlaceOf(IrExpr list, State state) => list.Type is { IsList: false, IsArray: false, IsView: false, IsString: false } ? null : list switch {
    IrLocalRef { Local: var local } when !this._captured.Contains(local) => state.Lists.GetValueOrDefault(local) ?? new(list.Type, local, null, null),
    IrFieldLoad { Target: IrLocalRef { Local: var holder }, Field.Name: var field } when !this._captured.Contains(holder) => new(list.Type, holder, field, null),
    // An array the source never writes again keeps its length, whatever runs.
    IrGlobalRef { Global: { Name: var table, Type.IsArray: true, Mutability: not IrGlobalMutability.Mutable } } => new(list.Type, null, null, null, table),
    IrGlobalRef { Global.Name: var global } => new(list.Type, null, null, global),
    IrConstRef { Constant.Name: var constant } => new(list.Type, null, null, null, constant),
    _ => null
  };

  /// <summary>An index in terms of what its variables were made from; <see langword="null"/> where it is made of more than variables and constants.</summary>
  private IrExpr? IndexOf(IrExpr index, State state) {
    IrExpr? Made(IrExpr part) => part switch {
      IrConst => part,
      IrLocalRef { Local: var local } => this._captured.Contains(local) ? null : state.Indexes.GetValueOrDefault(local, part),
      IrUnary or IrBinary or IrConvert when IrTree.Operands(part).Select(Made).ToList() is var operands && !operands.Contains(null) => IrTree.With(part, operands!),
      _ => null
    };

    return Made(index) is { } made && IrTree.Nodes(made).Count() <= LargestIndex ? made : null;
  }

  /// <summary>The comparison of an index with the length of a list a condition is, the index on the left.</summary>
  private (IrBinaryOp Op, Place List, IrExpr Index)? Compared(IrExpr condition, State state) {
    if (condition is not IrBinary { Op: >= IrBinaryOp.Equal } comparison)
      return null;

    var (op, index, length) = (comparison.Op, comparison.Left, comparison.Right);
    if (index is IrCollection)
      (op, index, length) = (op switch {
        IrBinaryOp.Less => IrBinaryOp.Greater,
        IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
        IrBinaryOp.Greater => IrBinaryOp.Less,
        IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
        _ => op
      }, length, index);

    return length is IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var list] } && this.PlaceOf(list, state) is { } place && this.IndexOf(index, state) is { } made ? (op, place, made) : null;
  }

  /// <summary>Whether a condition of the module is false because the index it compares is inside the list.</summary>
  private bool Fails(IrExpr condition, State state)
    => this.Compared(condition, state) is (IrBinaryOp.Equal or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual, var list, var index) && (state.IsInside(list, index)
      || (state.Least.TryGetValue(list, out var least) && least > 0 && condition is IrBinary comparison && this._largest.Value.IsBelow(comparison.Left is IrCollection ? comparison.Right : comparison.Left, index, least))
      || (state.Made.TryGetValue(list, out var made) && Compares(index).Any(number => this.TermOf(number, state) is { } term && state.Below.Contains((term, made)))));

  /// <summary>What a condition may compare for an index: the number, and where it is a counter of 64 bits that was found to fit, that counter as a <c>double</c>, which then holds it.</summary>
  private static IEnumerable<IrExpr> Compares(IrExpr index)
    => index is IrConvert { Contract: IrConversion.Trap, Type.Bits: <= 32, Operand: { Type: { IsInteger: true, IsEnum: false, Bits: 64 } } counter } ? [index, new IrConvert(IrType.F64, counter)] : [index];

  /// <summary>A number in terms of what its variables were made from; <see langword="null"/> where it is made of more than what has a name.</summary>
  private CppLengthTerm? TermOf(IrExpr value, State state) {
    var term = CppLengthTerm.Of(value, reference => this._captured.Contains(reference.Local) ? null : state.Indexes.GetValueOrDefault(reference.Local, reference), this._hidden, this.Given);
    this._counts |= term is { HasCount: true };
    return term;
  }

  /// <summary>The two numbers of a comparison with the smaller one in front, where its outcome tells which one that is.</summary>
  private static (IrExpr Less, IrExpr Than)? Ordered(IrExpr condition, bool holds) => condition switch {
    // Neither side of a comparison with a NaN is below the other, so where one fails it tells nothing.
    IrBinary { Left.Type.IsInteger: false } when !holds => null,
    IrBinary { Op: var op, Left: var left, Right: var right } => (op, holds) switch {
      (IrBinaryOp.Less, true) or (IrBinaryOp.GreaterOrEqual, false) => (left, right),
      (IrBinaryOp.Greater, true) or (IrBinaryOp.LessOrEqual, false) => (right, left),
      _ => null
    },
    _ => null
  };

  /// <summary>Adds what the outcome of a condition that was just evaluated tells.</summary>
  private void Learn(IrExpr condition, bool holds, State state) {
    switch (condition) {
      case IrUnary { Op: IrUnaryOp.LogicalNot } negation:
        this.Learn(negation.Operand, !holds, state);
        break;
      case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } both:
        if (both.Op == IrBinaryOp.LogicalAnd != holds)
          break;

        this.Learn(both.Right, holds, state);
        if (this.ChangesOf(both.Right).IsNone)
          this.Learn(both.Left, holds, state);

        break;
      default:
        if (this._elements is not null)
          this.LearnIndex(condition, holds, state);
        else if (this.Compared(condition, state) is var (op, list, index) && op == (holds ? IrBinaryOp.Less : IrBinaryOp.GreaterOrEqual))
          state.Inside.Add((list, index));

        if (Ordered(condition, holds) is var (less, than) && this.TermOf(less, state) is { } below && this.TermOf(than, state) is { } above)
          state.Below.Add((below, above));

        break;
    }
  }

  /// <summary>Walks an expression in the order it is evaluated and gives it back, with the writes in the bodies it holds settled.</summary>
  private IrExpr Expression(IrExpr expression, ref State state) {
    switch (expression) {
      case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } either: {
        var left = this.Expression(either.Left, ref state);
        var further = state.Copy();
        this.Learn(left, either.Op == IrBinaryOp.LogicalAnd, further);
        var right = this.Expression(either.Right, ref further);
        state = state.Meet(further);
        return Rebuilt(expression, [left, right]);
      }
      case IrConditional choice: {
        var condition = this.Expression(choice.Condition, ref state);
        var (chosen, other) = (state.Copy(), state.Copy());
        this.Learn(condition, true, chosen);
        this.Learn(condition, false, other);
        var (first, second) = (this.Expression(choice.WhenTrue, ref chosen), this.Expression(choice.WhenFalse, ref other));
        state = chosen.Meet(other);
        return Rebuilt(expression, [condition, first, second]);
      }
      case IrCoalesce coalesce: {
        var value = this.Expression(coalesce.Value, ref state);
        var absent = state.Copy();
        var fallback = this.Expression(coalesce.Fallback, ref absent);
        state = state.Meet(absent);
        return Rebuilt(expression, [value, fallback]);
      }
      case IrBind bind: {
        var value = this.Expression(bind.Value, ref state);
        this.Written(bind.Local, value, state);
        return Rebuilt(expression, [value]);
      }
      case IrBlockValue block: {
        var outside = state.Copy();
        state.Pending.Clear();
        var body = this.Block(block.Body, state, out state);
        var value = this.Expression(block.Value, ref state);
        if (this._elements is not null)
          state = state.Meet(outside);
        return block with { Body = body, Value = value };
      }
      case IrLambda lambda: {
        // What a closure gives back is no result of the function.
        var returned = this._returned.Count;
        var body = this.Block(lambda.Body, new(), out _);
        this._returned.RemoveRange(returned, this._returned.Count - returned);
        return lambda with { Body = body };
      }
    }

    var operands = new List<IrExpr>();
    var passed = this._calls is not null && CppWordFacts.Callee(expression) is { } called && this._calls.ContainsKey(called) ? new int[IrTree.Operands(expression).Count()] : null;
    foreach (var operand in IrTree.Operands(expression)) {
      operands.Add(this.Expression(operand, ref state));
      if (passed is not null)
        this.NoteArgument(passed, operands, state);
    }

    if (passed is not null)
      this._passed[expression] = this._passed.TryGetValue(expression, out var before) ? [.. passed.Zip(before, int.Min)] : passed;

    var changes = new Changes();
    this.AddNode(expression, changes, function => this.AddCall(function, changes));
    state.Forget(changes);
    if (expression is IrCollection { Op: IrCollectionOp.ListAdd or IrCollectionOp.ListInsert } && this.PlaceOf(operands[0], state) is { } grown && state.Least.TryGetValue(grown, out var least))
      state.Least[grown] = least + 1;

    if (this._elements is not null) {
      if (expression is IrArrayLoad load)
        this.Note(load.Array, load.Index, true, state);
      else if (CppDecidedSizes.TestOf(expression) is var (index, length, _))
        this.NoteTest(index, length, state);
      else if (expression is IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListSet, Arguments: var element })
        this.Note(element[0], element[1], element.Skip(2).All(value => this.ChangesOf(value).IsNone), state);
      else if (expression is IrIntrinsic { Op: IrIntrinsicOp.StrCodeUnitAt, Arguments: [var text, var at] })
        this.Note(text, at, true, state);
      else if (expression is IrIntrinsic { Op: IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig } word)
        this.NoteWord(word, state);
    } else if (expression is IrCollection { Op: IrCollectionOp.ListGet } || (expression is IrCollection { Op: IrCollectionOp.ListSet } && this.ChangesOf(operands[2]).IsNone))
      this.Know(operands[0], operands[1], state);

    return Rebuilt(expression, operands);
  }

  private void Know(IrExpr list, IrExpr index, State state) {
    if (this.PlaceOf(list, state) is { } place && this.IndexOf(index, state) is { } made)
      state.Inside.Add((place, made));
  }

  private static IrExpr Rebuilt(IrExpr expression, List<IrExpr> operands)
    => operands.SequenceEqual(IrTree.Operands(expression), ReferenceEqualityComparer.Instance) ? expression : IrTree.With(expression, operands);

  /// <summary>A variable has another value: what was known with it goes, and it stands for the place or the index it was made from.</summary>
  private void Written(IrLocal local, IrExpr? value, State state) {
    var changes = new Changes { Locals = { local } };
    // A value made from the one before is as long as that says, state = Mix(state).
    var least = (local.Type.IsList || local.Type.IsArray) && value is not (null or IrLocalRef) && !this._captured.Contains(local) ? this.LeastOf(value, state) : 0;
    var bounds = value is null || this._captured.Contains(local) ? [] : this.BoundsOf(local, value, state);
    state.Forget(changes);
    if (value is null || this._captured.Contains(local))
      return;

    Keep(local, bounds, changes, state);

    if (this.PlaceOf(value, state) is { } place && !changes.Writes(place))
      state.Lists[local] = place;
    else if (local.Type.IsList || local.Type.IsArray)
      this.Remember(new(local.Type, local, null, null), value, state, least);
    else if (local.Type == IrType.I32 && this.IndexOf(value, state) is { } index && !changes.Writes(index))
      state.Indexes[local] = index;
  }

  private IrBlock Block(IrBlock block, State state, out State after) {
    var statements = new List<IrStmt>();
    foreach (var statement in block.Statements)
      this.Statement(statement, ref state, statements);

    after = state;
    return block with { Statements = statements };
  }

  /// <summary>Walks a statement and adds what is left of it to those before it.</summary>
  private void Statement(IrStmt statement, ref State state, List<IrStmt> into) {
    switch (statement) {
      case IrBlock block:
        into.Add(this.Block(block, state, out state));
        return;
      case IrIf { Condition: var test, Else: var otherwise } when this._elements is null && this.Fails(test, state): {
        if (otherwise is null)
          return;

        if (AppendOf((IrIf)statement) is { } append)
          this._gone.Add(append);

        var count = into.Count;
        if (otherwise.Statements.Any(inner => inner is IrDeclare))
          into.Add(this.Block(otherwise, state, out state));
        else
          foreach (var inner in otherwise.Statements)
            this.Statement(inner, ref state, into);

        if (into.Count == count + 1)
          this.Fold(statement, into);

        return;
      }
      case IrIf conditional: {
        if (AppendOf(conditional) is { } added)
          this._kept.Add(added);

        var condition = this.Expression(conditional.Condition, ref state);
        Pass(state);
        var (chosen, other) = (state.Copy(), state.Copy());
        this.Learn(condition, true, chosen);
        this.Learn(condition, false, other);
        // An append at the length puts an element there.
        var appended = this.Compared(condition, state) is (IrBinaryOp.Equal, var list, var index) && conditional.Then.Statements is [IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [var target, IrLocalRef or IrConst] } }]
          && this.PlaceOf(target, state) == list ? (list, index) : ((Place, IrExpr)?)null;
        var then = this.Block(conditional.Then, chosen, out chosen);
        if (appended is { } known)
          chosen.Inside.Add(known);

        var rest = conditional.Else is { } fails ? this.Block(fails, other, out other) : null;
        state = chosen.Meet(other);
        into.Add(conditional with { Condition = condition, Then = then, Else = rest });
        return;
      }
      case IrWhile { Condition: var test } when this._elements is null && this.Fails(test, state):
        return;
      case IrWhile or IrFor or IrDoWhile:
        var before = into.LastOrDefault();
        into.Add(this.Loop(statement, state));
        this.Filled(statement, before, state);
        return;
    }

    // The filters of a try run after its body.
    var blocks = IrTree.Blocks(statement);
    if (statement is IrTry)
      state.Forget(this.ChangesOf(blocks));

    var expressions = new List<IrExpr>();
    foreach (var expression in IrTree.Expressions(statement))
      expressions.Add(this.Expression(expression, ref state));

    if (this._elements is not null && statement is IrStore store)
      this.Note(store.Array, store.Index, this.ChangesOf(store.Value).IsNone, state);
    Pass(state);
    if (statement is IrDeclare or IrAssign)
      this.Written(statement is IrDeclare declaration ? declaration.Local : ((IrAssign)statement).Local, expressions.FirstOrDefault(), state);
    else
      state.Forget(this.ChangesOf([statement]));

    // A switch and what else holds blocks: each starts from what no block changes, which is what holds behind them.
    var entry = state;
    into.Add(IrTree.With(statement, expressions, [.. blocks.Select(block => this.Block(block, entry.Copy(), out _))]));
    if (statement is IrReturn && expressions is [{ Type: { IsList: true } or { IsArray: true } } result])
      this.NoteReturned(result, state);

    if (statement is IrReturn or IrThrow or IrRethrow or IrBreak or IrContinue)
      state = state.Copy(true);
  }

  /// <summary>
  /// A loop: every pass starts without what one of them changes, and so does what follows; a variable given arrays as
  /// long as its first one keeps the length (#4927), and one that only gets smaller stays below what it was below (#4878).
  /// </summary>
  private IrStmt Loop(IrStmt loop, State state) {
    var changes = this.ChangesOf([loop]);
    var lengths = this.LengthsIn(changes, state);
    var falling = this.Falling(loop).Select(local => (Local: local, Bounds: this.BoundsOf(local, state))).ToList();
    state.Forget(changes);
    this.KeepLengths(loop, lengths, state);
    foreach (var (local, bounds) in falling)
      Keep(local, bounds, changes, state);

    var blocks = IrTree.Blocks(loop);
    var pass = state.Copy();
    if (loop is IrDoWhile) {
      var repeated = this.Block(blocks[0], pass, out _);
      var again = this.Expression(IrTree.Expressions(loop)[0], ref state);
      Pass(state);
      return IrTree.With(loop, [again], [repeated]);
    }

    var condition = this.Expression(IrTree.Expressions(loop)[0], ref pass);
    Pass(pass);
    this.Learn(condition, true, pass);
    // The step of a for holds no test, so nothing has to be known there; an element in it keeps its own.
    if (this._elements is not null)
      foreach (var step in blocks.Skip(1))
        this.Block(step, new(), out _);
    return IrTree.With(loop, [condition], [this.Block(blocks[0], pass, out _), .. blocks.Skip(1)]);
  }

  /// <summary>
  /// Writes the temporaries of a store that lost its test in their places: the frontend made them because
  /// the test and both writes name them. They stand in the order the operands are evaluated in, so the last
  /// one goes first, and one that stays keeps those before it. A value that changes anything stays: it is
  /// evaluated before the list and the index are read, and in its place it would be behind them.
  /// </summary>
  private void Fold(IrStmt source, List<IrStmt> into) {
    if (into[^1] is not IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListSet } })
      return;

    var reads = Reads(IrTree.Nodes(source));
    for (var argument = 2; argument >= 0 && into.Count > 1; --argument) {
      var store = (IrCollection)((IrExprStmt)into[^1]).Expression;
      if (store.Arguments[argument] is not IrLocalRef { Local: var local } || into[^2] is not IrDeclare { Initializer: { } value } declaration || declaration.Local != local)
        continue;

      if (this._captured.Contains(local) || this._assigned.Contains(local) || this._reads[local] != reads[local] || Reads(IrTree.Nodes(store))[local] != 1 || !this.ChangesOf(value).IsNone)
        return;

      into[^1] = new IrExprStmt(store with { Arguments = [.. store.Arguments.Select((operand, index) => index == argument ? value : operand)] }) { Origins = into[^1].Origins };
      into.RemoveAt(into.Count - 2);
      this._folded.Add(local);
    }
  }

}
