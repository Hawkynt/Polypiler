using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Keeps the order in which the IR evaluates the operands of an expression, left to right (#3262). C++
/// leaves the order of the arguments of a call and of the operands of an operator open - g++ evaluates
/// arguments right to left - and evaluates the value of an assignment before its place. An operand that does
/// not commute with a later one is <b>held</b>: evaluated into a variable of its own in front of the
/// statement, or, where the source does not evaluate it once and always, into one of an
/// <see cref="IrBlockValue"/> that the writer makes a lambda called in place. Every other operand commutes
/// with all that follow it, so moving what they hold in front of it changes nothing.
/// </summary>
internal sealed class CppOperandOrder {

  /// <summary>What evaluating an operand, <see langword="null"/> for a test, does: to the variables of its function, by themselves, and to everything else.</summary>
  private sealed record Doing(IrExpr? Operand, IrEffects Storage, HashSet<IrLocal> Reads, HashSet<IrLocal> Writes) {

    public bool HasEffect => this.Storage.WritesAnything || this.Writes.Count > 0;

    /// <summary>Whether it gives the same whether it runs before or after another; which of two traps comes first is left open.</summary>
    public bool Commutes(Doing other)
      => this.Storage.Commutes(other.Storage)
        && !(this.Storage.MayTrap && other.HasEffect) && !(other.Storage.MayTrap && this.HasEffect)
        && !this.Writes.Overlaps(other.Reads) && !this.Writes.Overlaps(other.Writes) && !other.Writes.Overlaps(this.Reads);

    /// <summary>Whether it may give a variable another value, itself or by a closure that shares it.</summary>
    public bool Gives(IrLocal local, bool isShared) => this.Writes.Contains(local) || (isShared && this.Storage.WritesAnything);

  }

  /// <summary>
  /// A read of a collection or a view, whose contents any other effect may change, and a call that writes only what it
  /// made; the effect summaries take the first for the worst and name a write for the second.
  /// </summary>
  private static readonly IrEffects _read = new() { ReadsEverything = true, Allocates = true, MayTrap = true };

  /// <summary>The test of a function value for <c>null</c>.</summary>
  private static readonly Doing _test = new(null, new() { MayTrap = true }, [], []);

  private readonly IrEffectTable _effects;
  private readonly CppConfinedWrites _confined;

  /// <summary>What a call writes whose effect summary only says that it may write everything.</summary>
  private readonly CppCalledWrites _called;

  private readonly HashSet<string> _constructors;
  private readonly IReadOnlySet<string> _steps;

  /// <summary>The names of the variables closures share and an assignment changes: another function may read and write them.</summary>
  private HashSet<string> _shared = [];

  /// <summary>The functions of instance methods, whose first parameter is an object.</summary>
  private readonly HashSet<string> _methods;

  /// <summary>The variables of the function that a call may give another value through a reference.</summary>
  private HashSet<IrLocal> _bound = [];

  private readonly HashSet<IrLocal> _receivers = [];
  private readonly HashSet<IrExpr> _chained = new(ReferenceEqualityComparer.Instance);

  /// <summary>The arguments of the parameters that show what they are given while their function runs.</summary>
  private readonly HashSet<IrExpr> _shown = new(ReferenceEqualityComparer.Instance);

  /// <summary>The object the function rewritten is a method of.</summary>
  private IrLocal? _self;

  /// <summary>The variables that hold operands in the function or the lambda being rewritten.</summary>
  private List<IrLocal> _held = [];

  /// <summary>How many operands of the function are held, so that each variable has a name of its own.</summary>
  private int _count;

  private CppOperandOrder(IrModule module, IReadOnlySet<string> steps, IReadOnlySet<(string Function, int Index)> shown) {
    if (shown.Count > 0)
      this._shown.UnionWith(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).SelectMany(node => CppForms.Shown(node, shown)));
    this._steps = steps;
    this._effects = IrEffectQuery.Of(module);
    this._confined = new(module);
    this._called = new(module);
    this._constructors = [.. module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors).Select(constructor => constructor.Function)];
    this._methods = [.. module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).Where(method => !method.IsStatic).Select(method => method.Function)];
  }

  /// <summary>The calls of a base or an own constructor whose arguments C++ has to evaluate in order.</summary>
  public IReadOnlySet<IrExpr> Chained => this._chained;

  /// <summary>The variables that hold the receiver of a call, which is tested for <c>null</c> before the arguments run.</summary>
  public IReadOnlySet<IrLocal> Receivers => this._receivers;

  /// <summary>A module whose operands are evaluated in the order of the IR whatever order C++ takes.</summary>
  /// <param name="module">The legalized module.</param>
  /// <param name="steps">The constructors of the classes made in two steps, whose statements stand in a method.</param>
  /// <param name="shown">The parameters that show what they are given while their function runs (<see cref="CppReadSlices"/>).</param>
  /// <param name="order">What the writer has to know of it.</param>
  /// <returns>The module; a function without such operands is the same one.</returns>
  public static IrModule Keep(IrModule module, IReadOnlySet<string> steps, IReadOnlySet<(string Function, int Index)> shown, out CppOperandOrder order) {
    var keeper = order = new(module, steps, shown);
    var functions = module.Functions.Select(keeper.Function).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private IrFunction Function(IrFunction function) {
    if (!IrTree.Nodes(function.Body).Any(this.HasEffect))
      return function;

    // A local function that calls itself is given its variable once, before anything calls it.
    var recursive = CppRecursiveFunctions.Of(function);
    var assigned = Assigned(function.Body).Where(local => recursive.Of(local) is null).ToHashSet();
    this._shared = [.. CppInPlace.Captured(function.Body).Where(assigned.Contains).Select(local => local.Name)];
    this._bound = IrReferences.Bound(function);
    this._held = [];
    this._count = 0;
    this._self = this._constructors.Contains(function.Name) || this._methods.Contains(function.Name) ? function.Parameters[0] : null;
    // A class initialises its base first of all: nothing can stand in front of that call.
    if (this._constructors.Contains(function.Name) && !this._steps.Contains(function.Name) && function.Body.Statements is [IrExprStmt { Expression: IrCall chained } first, ..] && this._constructors.Contains(chained.Function)) {
      var call = chained with { Arguments = [.. chained.Arguments.Select(this.InPlace)] };
      if (this.Conflicts(chained.Arguments).Any(conflict => conflict))
        this._chained.Add(call);
      var others = this.Block(function.Body with { Statements = [.. function.Body.Statements.Skip(1)] });
      return function with { Locals = [.. function.Locals, .. this._held], Body = others with { Statements = [first with { Expression = call }, .. others.Statements] } };
    }

    var body = this.Block(function.Body);
    return function with { Locals = [.. function.Locals, .. this._held], Body = body };
  }

  private IrBlock Block(IrBlock block) {
    var statements = new List<IrStmt>();
    foreach (var statement in block.Statements)
      this.Statement(statement, statements);
    return block with { Statements = statements };
  }

  private void Statement(IrStmt statement, List<IrStmt> into) {
    if (statement is IrBlock block) {
      into.Add(this.Block(block));
      return;
    }

    var expressions = IrTree.Expressions(statement);
    var front = new List<IrStmt>();
    IReadOnlyList<IrExpr> rewritten = statement is IrWhile or IrDoWhile or IrFor or IrTry
      ? [.. expressions.Select(this.InPlace)]
      : this.Operands(expressions, front, statement is IrFieldStore { Target.Type.IsObject: false });
    this._held.AddRange(front.OfType<IrDeclare>().Select(declare => declare.Local));
    into.AddRange(front);
    // x = 2 * ++x and x = 2 * (x = y) are in order, but gcc warns of them (-Wsequence-point).
    if (statement switch { IrAssign { Local: var local } => Assigns(rewritten[0], local), IrGlobalAssign { Global: var global } => Steps(rewritten[0], global), _ => false }) {
      var value = this.Hold(rewritten[0], into);
      this._held.Add(value.Local);
      rewritten = [value];
    }

    into.Add(IrTree.With(statement, rewritten, [.. IrTree.Blocks(statement).Select(this.Block)]));
  }

  /// <summary>An expression that is not evaluated once and always: what it holds is held where it stands.</summary>
  private IrExpr InPlace(IrExpr expression) {
    var front = new List<IrStmt>();
    var value = this.Expression(expression, front);
    return front.Count == 0 ? value : new IrBlockValue(new IrBlock(front), value);
  }

  private IrExpr Expression(IrExpr expression, List<IrStmt> front) {
    switch (expression) {
      case IrLambda lambda: {
        var outer = this._held;
        this._held = [];
        var body = this.Block(lambda.Body);
        var made = lambda with { Locals = [.. lambda.Locals, .. this._held], Body = body };
        this._held = outer;
        return made;
      }
      case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } or IrConditional or IrCoalesce: {
        var operands = IrTree.Operands(expression);
        return IrTree.With(expression, [this.Expression(operands[0], front), .. operands.Skip(1).Select(this.InPlace)]);
      }
      // C++ evaluates what stands in braces left to right: nothing is held, but what an operand holds must not
      // overtake one in front of it.
      case IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } or IrCollection { Op: IrCollectionOp.ListOf } or IrStructNew: {
        var operands = IrTree.Operands(expression);
        var isPassed = this.Passed(operands);
        return IrTree.With(expression, [.. operands.Select((operand, index) => isPassed[index] ? this.InPlace(operand) : this.Expression(operand, front))]);
      }
      case IrInvoke call:
        return IrTree.With(call, this.Operands(IrTree.Operands(call), front, isTested: !IsMade(call.Callee)));
      case IrMethodCall { Target: { } target } call when target is not IrLocalRef { Local: var local } || local != this._self:
        return this.Called(call, target, front);
      default: {
        var operands = IrTree.Operands(expression);
        return operands.Count == 0 ? expression : IrTree.With(expression, this.Operands(operands, front));
      }
    }
  }

  /// <summary>
  /// A call of a method of an object, which the IR tests for <c>null</c> before it evaluates the arguments, as
  /// <c>ply_nonnull(target)->method(…)</c> does. An argument evaluated in front must not overtake that test, nor
  /// one that gives the place of the object another take the object away: the receiver is held then, tested.
  /// </summary>
  private IrMethodCall Called(IrMethodCall call, IrExpr target, List<IrStmt> front) {
    var ahead = new List<IrStmt>();
    var isReplaced = this.Conflicts([target, .. call.Arguments])[0];
    var arguments = this.Operands(call.Arguments, ahead);
    var receiver = this.Expression(target, front);
    if (ahead.Count > 0 || isReplaced) {
      var held = new IrLocal($"receiver.{++this._count}", target.Type);
      this._receivers.Add(held);
      front.Add(new IrDeclare(held, receiver));
      receiver = new IrLocalRef(held);
    }

    front.AddRange(ahead);
    return call with { Target = receiver, Arguments = arguments };
  }

  /// <summary>
  /// The operands of an expression or a store, those that do not commute with a later one read from the
  /// variables that hold them; <paramref name="intoFirst"/> for a store into the value the first one names,
  /// <paramref name="isTested"/> for a call of the first one, which is tested for <c>null</c> behind the arguments:
  /// one with an effect must not come after that test, which C++ makes in front of them.
  /// </summary>
  private List<IrExpr> Operands(IReadOnlyList<IrExpr> operands, List<IrStmt> front, bool intoFirst = false, bool isTested = false) {
    var conflicts = this.Conflicts(operands);
    Doing[] last = isTested ? [_test] : [];
    for (var index = 1; isTested && index < operands.Count; ++index)
      conflicts[index] |= !last.All(this.Does(operands[index]).Commutes);
    var result = new List<IrExpr>(operands.Count);
    for (var index = 0; index < operands.Count; ++index)
      result.Add(conflicts[index] ? this.Held(operands[index], [.. operands.Skip(index + 1).Select(this.Does), .. last], front, intoFirst && index == 0) : this.Expression(operands[index], front));
    return result;
  }

  /// <summary>Whether a function value is made where it stands, so that it is never <c>null</c>.</summary>
  /// <param name="function">The function value.</param>
  public static bool IsMade(IrExpr function) => function is IrLambda or IrFunctionRef or IrBoundMethod;

  /// <summary>For each operand whether it does not commute with a later one.</summary>
  private bool[] Conflicts(IReadOnlyList<IrExpr> operands) => this.Compared(operands, static (does, index) => does.Skip(index + 1));

  /// <summary>For each operand whether it does not commute with an earlier one.</summary>
  private bool[] Passed(IReadOnlyList<IrExpr> operands) => this.Compared(operands, static (does, index) => does.Take(index));

  private bool[] Compared(IReadOnlyList<IrExpr> operands, Func<IReadOnlyList<Doing>, int, IEnumerable<Doing>> others) {
    if (operands.Count < 2 || !operands.SelectMany(IrTree.Nodes).Any(this.HasEffect))
      return new bool[operands.Count];

    var does = operands.Select(this.Does).ToList();
    return [.. does.Select((own, index) => others(does, index).Any(other => !own.Commutes(other)))];
  }

  /// <summary>
  /// An operand evaluated in front. A container read from its place, and a struct a store writes into, stays
  /// there, as a copy would no longer be the one the program writes: C++ passes it by reference, and only what
  /// names the place is evaluated in front.
  /// </summary>
  private IrExpr Held(IrExpr operand, List<Doing> later, List<IrStmt> front, bool isPlace) {
    if (operand is IrRef reference)
      return this.HeldReference(reference, later, front);

    // What such a parameter shows the whole of is shown where the call takes it, as the reference to the container would be.
    if (this._shown.Contains(operand) && operand is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var whole] } && IsPlace(whole))
      return IrTree.With(operand, [this.Held(whole, later, front, false)]);

    if (isPlace || HoldsContainer(operand.Type)) {
      IrExpr Part(IrExpr part) => later.All(this.Does(part).Commutes) ? this.Expression(part, front) : this.Held(part, later, front, part.Type.IsStruct);
      switch (operand) {
        // One a later operand gives another container is held, as the call must see the one of its turn.
        case IrLocalRef { Local: var local } when !later.Any(other => other.Gives(local, this._shared.Contains(local.Name))):
        case IrGlobalRef when isPlace || !this.IsReplaced(operand, later):
        case IrRefLoad when isPlace || !this.IsReplaced(operand, later):
          return operand;
        case IrFieldLoad or IrArrayLoad or IrUnwrap or IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.MapGet } when isPlace || !this.IsReplaced(operand, later):
          return IrTree.With(operand, [.. IrTree.Operands(operand).Select(Part)]);
      }
    }

    return this.Hold(this.Expression(operand, front), front);
  }

  /// <summary>
  /// Whether a later operand gives the field, the global or the element a container is read from another one, by its
  /// name or through a reference of the function (#3527), or the struct whose field it is. What a reference names may
  /// be any place of its type.
  /// </summary>
  private bool IsReplaced(IrExpr container, List<Doing> later) {
    var named = container switch {
      IrFieldLoad load => new IrPlace(IrPlaceKind.Field, load.Field.Name),
      IrGlobalRef { Global: var global } => new IrPlace(IrPlaceKind.Global, global.Name),
      _ => new IrPlace(IrPlaceKind.Elements, container.Type.ToString())
    };
    return later.Where(other => other.Storage.WritesEverything).Any(other => container is IrRefLoad || IsGiven(container, this._called.Of([new IrExprStmt(other.Operand!)])))
      || later.SelectMany(other => other.Storage.Writes).Any(written => written.Kind switch {
        IrPlaceKind.Referent => this._bound.Any(reference => reference.Name == written.Name && reference.Type == container.Type),
        IrPlaceKind.Elements => written == named,
        _ => written == named || container is IrRefLoad
      })
      || (container is IrFieldLoad { Target: { Type.IsStruct: true } whole }
        && (whole is IrLocalRef { Local: var local } ? later.Any(other => other.Gives(local, this._shared.Contains(local.Name))) : this.IsReplaced(whole, later)));
  }

  /// <summary>
  /// Whether what a virtual call, a function value or an operation of a list runs gives a place another container (#3998).
  /// An element of a list also moves when the list grows, which leaves a reference to it behind.
  /// </summary>
  private static bool IsGiven(IrExpr container, CppWritten written) => container switch {
    IrFieldLoad { Field: var field } => written.Fields.Contains(field),
    IrGlobalRef { Global: var global } => written.Globals.Contains(global),
    IrArrayLoad { Type: var type } => written.Elements.Contains(type),
    IrCollection { Arguments: [var from, ..] } => written.Containers.Contains(from.Type) || written.Grown.Contains(from.Type),
    _ => false
  };

  /// <summary>
  /// A reference bound in front of the statement (#3518): the index and the object are evaluated and checked there.
  /// What a call may take away from its place is held as well, so that the reference does not outlive it.
  /// </summary>
  private IrRef HeldReference(IrRef reference, List<Doing> later, List<IrStmt> front) {
    var parts = CppReferences.Parts(reference.Place);
    // Binding a variable has no effect and reads nothing, so what is held here is in an array or an object.
    var holder = parts[0];
    var lasts = holder is IrLocalRef { Local: var local } && !later.Any(other => other.Gives(local, this._shared.Contains(local.Name)));
    var place = CppReferences.With(reference.Place, [lasts ? holder : this.Hold(this.Expression(holder, front), front), .. parts.Skip(1).Select(part => this.Expression(part, front))]);
    var held = new IrLocal($"held.{++this._count}", place.Type) { Mode = IrLocalMode.Ref };
    front.Add(new IrDeclare(held, new IrRef(place)));
    return new(new IrRefLoad(held));
  }

  /// <summary>A variable of its own that holds a value.</summary>
  private IrLocalRef Hold(IrExpr value, List<IrStmt> front) {
    if (IsWindow(value.Type))
      value = this.Kept(value, front);
    // No name of a source holds a point, so the variable is none of the function's.
    var held = new IrLocal($"held.{++this._count}", value.Type);
    front.Add(new IrDeclare(held, value));
    return new(held);
  }

  /// <summary>A view whose new arrays and memories are held too: a <c>std::span</c> of a temporary dangles after its statement.</summary>
  private IrExpr Kept(IrExpr view, List<IrStmt> front) => IrTree.With(view, [.. IrTree.Operands(view).Select(operand
    => IsWindow(operand.Type) ? this.Kept(operand, front) : (HoldsContainer(operand.Type) || operand.Type.IsMemory) && !IsPlace(operand) ? this.Hold(operand, front) : operand)]);

  /// <summary>Whether a value of a type refers to elements something else keeps.</summary>
  private static bool IsWindow(IrType type) => type.IsView || type.IsPointer;

  /// <summary>Whether an expression names a container that a variable, a field or an element keeps.</summary>
  private static bool IsPlace(IrExpr container) => container is IrLocalRef or IrGlobalRef or IrRefLoad or IrConstRef or IrFieldLoad or IrArrayLoad
    or IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.MapGet } || (container is IrUnwrap unwrap && IsPlace(unwrap.Value));

  private static bool HoldsContainer(IrType type) => type.Kind is IrTypeKind.Array or IrTypeKind.List or IrTypeKind.Map or IrTypeKind.Set
    || (type.Underlying is { } underlying && HoldsContainer(underlying));

  private Doing Does(IrExpr operand) {
    var (reads, writes) = (new HashSet<IrLocal>(), new HashSet<IrLocal>());
    var storage = IrEffects.None;
    var pending = new Stack<IrExpr>([operand]);
    while (pending.TryPop(out var node)) {
      storage = storage.With(this.Effects(node));
      if (node is IrLocalRef reference)
        reads.Add(reference.Local);
      if (Written(node) is { } written)
        writes.Add(written);
      foreach (var passed in CppReferences.PassedBy(node)) {
        reads.Add(passed);
        writes.Add(passed);
      }

      // The body of a lambda called in place runs here; its own variables are nobody else's.
      if (CppInPlace.Of(node) is { } lambda) {
        reads.UnionWith(lambda.Captures);
        writes.UnionWith(Assigned(lambda.Body).Intersect(lambda.Captures));
      }

      foreach (var inner in node is IrRef { Place: var place } ? CppReferences.Parts(place) : IrTree.Operands(node))
        pending.Push(inner);
    }

    return new(operand, storage with { Reads = this.Shared(storage.Reads), Writes = this.Shared(storage.Writes) }, reads, writes);
  }

  private IrEffects Effects(IrExpr node)
    => CppConfinedWrites.IsRead(node) || this._confined.Holds(node) ? _read : this._effects.Node(node);

  /// <summary>The places without the variables of the function no closure shares, which nothing it calls can reach.</summary>
  private HashSet<IrPlace> Shared(IReadOnlySet<IrPlace> places)
    => [.. places.Where(place => place.Kind != IrPlaceKind.Local || this._shared.Contains(place.Name))];

  /// <summary>The variables the statements of a function and of its closures assign after their declaration.</summary>
  /// <param name="block">The statements.</param>
  public static IEnumerable<IrLocal> Assigned(IrBlock block) {
    var inner = IrTree.Nodes(block).OfType<IrLambda>().SelectMany(lambda => Assigned(lambda.Body));
    return CppInPlace.Statements(block).OfType<IrAssign>().Select(assign => assign.Local).Concat(IrTree.Nodes(block).Select(Written).OfType<IrLocal>()).Concat(IrTree.Nodes(block).SelectMany(CppReferences.PassedBy)).Concat(inner);
  }

  /// <summary>Whether an expression assigns a variable itself, not by a closure or a lambda.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="local">The variable.</param>
  public static bool Assigns(IrExpr expression, IrLocal local) => IrTree.Nodes(expression).Any(node => Written(node) == local);

  /// <summary>Whether an expression steps a global itself, not by a call.</summary>
  private static bool Steps(IrExpr expression, IrGlobal global) => IrTree.Nodes(expression).Any(node => node is IrStep { Target: IrGlobalRef { Global: var stepped } } && ReferenceEquals(stepped, global));

  /// <summary>The variable a node of an expression assigns itself.</summary>
  private static IrLocal? Written(IrExpr node) => node switch {
    IrBind bind => bind.Local,
    IrStep { Target: IrLocalRef target } => target.Local,
    _ => null
  };

  private bool HasEffect(IrExpr node) => Written(node) is not null || CppInPlace.Of(node) is not null || this.Effects(node).WritesAnything;

}
