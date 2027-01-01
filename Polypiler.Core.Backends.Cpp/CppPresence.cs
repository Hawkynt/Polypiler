using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Which places of a module are known to hold something where they are read (#3471): behind a test for
/// <c>null</c>, behind a use that throws on it, or given a new object. A place is a variable, a field of the object a
/// variable holds, or a global, of an object, a container or a string; what may write it takes the knowledge away: an
/// assignment, a store into the field of any object, and a call that may write the field or the global. C++ leaves
/// the order of the operands of an expression open, so what one of them shows holds only behind the whole of it;
/// <c>&amp;&amp;</c>, <c>||</c> and <c>?:</c> have an order. A loop starts without what it writes itself, so one walk
/// is enough. A variable a closure shares and something assigns is never known.
/// The class of an object is known in the same way (#4655), behind a type test and behind a cast.
/// </summary>
internal sealed class CppPresence {

  /// <summary>
  /// A place: a variable, a field of the object a variable holds, or a global by its name. With a class it is the
  /// knowledge that an object the place holds is one of that class, not that it holds one.
  /// </summary>
  private readonly record struct Place(IrLocal? Local, IrField? Field, string? Global, IrClassType? Class = null);

  /// <summary>Compares places with a field as itself, not by its value: two classes may have fields that are written alike.</summary>
  private sealed class ByField : IEqualityComparer<Place> {

    public static ByField Instance { get; } = new();

    public bool Equals(Place left, Place right) => ReferenceEquals(left.Field, right.Field) && left.Local == right.Local && left.Global == right.Global && ReferenceEquals(left.Class, right.Class);

    public int GetHashCode(Place place) => HashCode.Combine(place.Local, place.Global, IdentityOf(place.Field), IdentityOf(place.Class));

    private static int IdentityOf(object? part) => part is null ? 0 : RuntimeHelpers.GetHashCode(part);

  }

  /// <summary>What is known at a point of a function: the places that hold something; everything where no path leads.</summary>
  private sealed class State(IEnumerable<Place> places, bool isDead) {

    public HashSet<Place> Places { get; } = new(places, ByField.Instance);

    public bool IsDead { get; } = isDead;

    public State Copy() => new(this.Places, this.IsDead);

    public State Dead() => new(this.Places, true);

    /// <summary>What two paths that meet both know.</summary>
    public State Meet(State other) => this.IsDead ? other.Copy() : other.IsDead ? this.Copy() : new(this.Places.Where(other.Places.Contains), false);

    public void Become(State other) {
      this.Places.Clear();
      this.Places.UnionWith(other.Places);
    }

  }

  private readonly IrEffectTable _effects;
  private readonly IReadOnlySet<IrLocal> _tested;
  private readonly HashSet<string> _instances;

  /// <summary>The functions that join views or copy one: their result is a new array.</summary>
  private readonly HashSet<string> _joins;

  private readonly HashSet<IrExpr> _known = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<IrExpr> _open = new(ReferenceEqualityComparer.Instance);

  /// <summary>The casts of an object known to be of the class, and those that stand where it is not.</summary>
  private readonly HashSet<IrCast> _proven = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<IrCast> _unproven = new(ReferenceEqualityComparer.Instance);

  /// <summary>What is known in front of the first pass of a loop, without what the loop writes, and the variables that are never known there.</summary>
  private readonly Dictionary<IrStmt, (State Known, HashSet<IrLocal> Shared)> _loops = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether evaluating an expression may write a place, by the expression.</summary>
  private readonly Dictionary<IrExpr, bool> _writes = new(ReferenceEqualityComparer.Instance);

  private HashSet<IrLocal> _shared = [];

  /// <summary>Walks a module.</summary>
  /// <param name="module">The module that is written.</param>
  /// <param name="tested">The variables whose first value is tested where they are declared.</param>
  public CppPresence(IrModule module, IReadOnlySet<IrLocal> tested) {
    this._effects = IrEffectQuery.Of(module);
    this._tested = tested;
    this._instances = [.. module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors.Select(constructor => constructor.Function)
      .Concat(type.Methods.Where(method => !method.IsStatic).Select(method => method.Function)))];
    this._joins = [.. CppJoins.Written(module), .. CppElementCopies.Written(module), .. CppFills.Written(module)];
    foreach (var function in module.Functions)
      this.Walk(function);
  }

  /// <summary>Whether a value is known not to be <c>null</c> wherever the module has the expression.</summary>
  /// <param name="value">The expression as it stands in the module; one the walk has not seen is not known.</param>
  public bool Holds(IrExpr value) => value is IrNew || (this._known.Contains(value) && !this._open.Contains(value));

  /// <summary>Whether the object a cast is given is known to be of its class, if there is one, wherever the module has the cast.</summary>
  /// <param name="cast">The cast as it stands in the module; one the walk has not seen is not known.</param>
  public bool IsProven(IrCast cast) => this._proven.Contains(cast) && !this._unproven.Contains(cast);

  /// <summary>Whether a value is known not to be <c>null</c> in front of a loop, whatever its passes show.</summary>
  /// <param name="loop">The loop as it stands in the module.</param>
  /// <param name="value">The expression, which stands in the loop.</param>
  public bool HoldsBefore(IrStmt loop, IrExpr value)
    => this._loops.TryGetValue(loop, out var before) && PlacesOf(value, before.Shared).Any(before.Known.Places.Contains);

  private void Walk(IrFunction function) {
    var written = Written(function.Body).ToHashSet();
    this._shared = [.. CppInPlace.Captured(function.Body).Where(written.Contains), .. IrReferences.Bound(function)];
    var state = new State([], false);
    if (this._instances.Contains(function.Name))
      state.Places.Add(new(function.Parameters[0], null, null));
    this.Block(function.Body, state);
  }

  /// <summary>The variables something gives a value after their declaration, in the closures of a block too.</summary>
  private static IEnumerable<IrLocal> Written(IrBlock block) {
    foreach (var statement in IrBodies.Statements(block))
      if (statement is IrAssign { Local: var assigned })
        yield return assigned;

    foreach (var node in IrTree.Nodes(block))
      if (node is IrBind { Local: var bound })
        yield return bound;
      else if ((node as IrLambda)?.Body is { } body)
        foreach (var local in Written(body))
          yield return local;
  }

  private static bool IsTracked(IrType type) => !type.IsVolatile && (type.IsObject || CppForm.IsContainer(type) || CppForm.IsText(type));

  /// <summary>Whether a node may run code that writes a field or a global.</summary>
  private static bool Calls(IrExpr node) => node is IrCall or IrMethodCall or IrNew or IrSequence or IrAwait or IrAsync or IrHost or IrForeignCall
    || (node is IrInvoke && CppInPlace.Of(node) is null);

  /// <summary>Whether evaluating an expression may write a place.</summary>
  private bool Writes(IrExpr expression) {
    if (!this._writes.TryGetValue(expression, out var writes))
      this._writes[expression] = writes = expression is IrBind or IrBlockValue || Calls(expression) || CppInPlace.Of(expression) is not null || IrTree.Operands(expression).Any(this.Writes);
    return writes;
  }

  /// <summary>The places an expression reads its value from: one, two for an assignment that is a value, none for any other.</summary>
  private static IEnumerable<Place> PlacesOf(IrExpr value, HashSet<IrLocal> shared) => !IsTracked(value.Type) ? [] : value switch {
    IrLocalRef { Local: var local } when !shared.Contains(local) => [new Place(local, null, null)],
    IrFieldLoad { Target: IrLocalRef { Local: var holder }, Field: var field } when !shared.Contains(holder) => [new Place(holder, field, null)],
    IrGlobalRef { Global: var global } => [new Place(null, null, global.Name)],
    IrBind { Local: var bound } bind when !shared.Contains(bound) => [new Place(bound, null, null), .. PlacesOf(bind.Value, shared)],
    IrBlockValue block => PlacesOf(block.Value, shared),
    IrCast cast => PlacesOf(cast.Value, shared),
    _ => []
  };

  /// <summary>Knows the class of the object a value is, where it holds one.</summary>
  private void KnowClass(IrExpr value, IrType type, State state) {
    if (type.Declaration is IrClassType known)
      state.Places.UnionWith(PlacesOf(value, this._shared).Select(place => place with { Class = known }));
  }

  /// <summary>Whether an object a value is, where it is one, is of a class: that of the value, or one known of its place.</summary>
  private bool IsOf(IrExpr value, IrClassType type, State state) => value.Type.Declaration is IrClassType own && (own.DerivesFrom(type)
    || PlacesOf(value, this._shared).Any(place => state.Places.Any(known => known.Class is { } shown && shown.DerivesFrom(type) && ByField.Instance.Equals(known, place with { Class = shown }))));

  private void Know(IrExpr value, State state) => state.Places.UnionWith(PlacesOf(value, this._shared));

  private static void Forget(IrLocal local, State state) => state.Places.RemoveWhere(place => place.Local == local);

  /// <summary>Forgets what a call may write: the fields and the globals its effects name, or all of them.</summary>
  private void ForgetCalled(IrExpr call, State state) {
    var effects = this._effects.Node(call);
    // What a reference of the function names may be any field and any global.
    if (effects.Writes.Any(place => place.Kind == IrPlaceKind.Referent)) {
      ForgetStorage(state);
      return;
    }

    state.Places.RemoveWhere(place => place.Field is { } field
      ? effects.WritesEverything || effects.Writes.Contains(new(IrPlaceKind.Field, field.Name))
      : place.Global is { } global && (effects.WritesEverything || effects.Writes.Contains(new(IrPlaceKind.Global, global))));
  }

  /// <summary>Forgets every field and every global.</summary>
  private static void ForgetStorage(State state) => state.Places.RemoveWhere(place => place.Local is null || place.Field is not null);

  /// <summary>Forgets every place evaluating an expression may write.</summary>
  private void ForgetWritten(IrExpr expression, State state) {
    if (!this.Writes(expression))
      return;

    foreach (var node in IrTree.Nodes(expression))
      if (node is IrBind bind)
        Forget(bind.Local, state);
      else if (node is IrBlockValue block)
        this.ForgetWritten([block.Body], state);
      else if (CppInPlace.Of(node) is { } lambda)
        this.ForgetWritten([lambda.Body], state);
      else if (Calls(node))
        this.ForgetCalled(node, state);
  }

  /// <summary>Forgets every place the statements of blocks may write.</summary>
  private void ForgetWritten(IReadOnlyList<IrBlock> blocks, State state) {
    foreach (var statement in blocks.SelectMany(IrBodies.Statements)) {
      switch (statement) {
        case IrDeclare declaration:
          Forget(declaration.Local, state);
          break;
        case IrAssign assignment:
          Forget(assignment.Local, state);
          break;
        case IrFieldStore store:
          state.Places.RemoveWhere(place => ReferenceEquals(place.Field, store.Field));
          break;
        case IrGlobalAssign assignment:
          state.Places.RemoveWhere(place => place.Global == assignment.Global.Name);
          break;
        case IrRefStore:
          ForgetStorage(state);
          break;
        case IrForEachCollection loop:
          foreach (var variable in new[] { loop.Element, loop.Value }.OfType<IrLocal>())
            Forget(variable, state);
          break;
        case IrForEachSequence loop:
          // The sequence runs code of its own.
          Forget(loop.Element, state);
          ForgetStorage(state);
          break;
        case IrUsing scope:
          Forget(scope.Resource, state);
          ForgetStorage(state);
          break;
        case IrTry attempt:
          foreach (var variable in attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>())
            Forget(variable, state);
          break;
      }

      foreach (var expression in IrTree.Expressions(statement))
        this.ForgetWritten(expression, state);
    }
  }

  /// <summary>Whether a value just walked is never <c>null</c>.</summary>
  private bool IsPresent(IrExpr value, State state) => value switch {
    IrNew or IrStrConst or IrConstRef or IrNewArray or IrIntrinsic => true,
    IrCollection { Op: var op } => op is IrCollectionOp.ListNew or IrCollectionOp.ListOf or IrCollectionOp.ListFromArray or IrCollectionOp.ListCopyToArray or IrCollectionOp.MapNew or IrCollectionOp.SetNew,
    IrCall { Function: var name } => this._joins.Contains(name),
    IrConditional choice => this.IsPresent(choice.WhenTrue, state) && this.IsPresent(choice.WhenFalse, state),
    _ => PlacesOf(value, this._shared).Any(state.Places.Contains)
  };

  /// <summary>What is known where a condition holds and where it does not.</summary>
  private (State True, State False) Condition(IrExpr condition, State state) {
    switch (condition) {
      case IrConst { Value: var truth }:
        return truth != 0 ? (state.Copy(), state.Dead()) : (state.Dead(), state.Copy());
      case IrUnary { Op: IrUnaryOp.LogicalNot } negation: {
        var (holds, fails) = this.Condition(negation.Operand, state);
        return (fails, holds);
      }
      case IrBinary { Op: IrBinaryOp.LogicalAnd } both: {
        var (left, leftFails) = this.Condition(both.Left, state);
        var (right, rightFails) = this.Condition(both.Right, left);
        return (right, leftFails.Meet(rightFails));
      }
      case IrBinary { Op: IrBinaryOp.LogicalOr } either: {
        var (left, leftFails) = this.Condition(either.Left, state);
        var (right, rightFails) = this.Condition(either.Right, leftFails);
        return (left.Meet(right), rightFails);
      }
      case IrIsNull { Value: var value }:
        return this.Tested(value, state);
      case IrReferenceEquals { Left: var left, Right: IrNull }:
        return this.Tested(left, state);
      case IrReferenceEquals { Left: IrNull, Right: var right }:
        return this.Tested(right, state);
      case IrTypeTest { Value: var value, Target: var type }: {
        var (fails, holds) = this.Tested(value, state);
        this.KnowClass(value, type, holds);
        return (holds, fails);
      }
      default:
        this.Expression(condition, state);
        return (state.Copy(), state.Copy());
    }
  }

  private (State Null, State Given) Tested(IrExpr value, State state) {
    this.Expression(value, state);
    var given = state.Copy();
    this.Know(value, given);
    return (state.Copy(), given);
  }

  /// <summary>Walks an expression, changing what is known to what holds behind it.</summary>
  private void Expression(IrExpr expression, State state) {
    switch (expression) {
      case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } or IrUnary { Op: IrUnaryOp.LogicalNot } or IrIsNull or IrTypeTest or IrReferenceEquals { Left: IrNull } or IrReferenceEquals { Right: IrNull }: {
        var (holds, fails) = this.Condition(expression, state);
        state.Become(holds.Meet(fails));
        return;
      }
      case IrConditional choice: {
        var (chosen, other) = this.Condition(choice.Condition, state);
        this.Expression(choice.WhenTrue, chosen);
        this.Expression(choice.WhenFalse, other);
        state.Become(chosen.Meet(other));
        return;
      }
      case IrBind bind:
        this.Expression(bind.Value, state);
        this.Give(bind.Local, bind.Value, state);
        return;
      case IrBlockValue block:
        state.Become(this.Block(block.Body, state.Copy(), block.Value));
        return;
      case IrInvoke when CppInPlace.Of(expression) is { } called:
        this.Block(called.Body, state.Copy());
        this.ForgetWritten(expression, state);
        return;
      case IrLambda lambda:
        this.Block(lambda.Body, new([], false));
        return;
    }

    // What the operation throws on null for has something behind it.
    this.Operands(IrTree.Operands(expression), expression switch {
      IrFieldLoad { Target: { Type.IsObject: true } target, Field: var field } when field != IrExceptionClass.Message => target,
      IrMethodCall { Target: { } target } => target,
      IrArrayLoad load => load.Array,
      IrArrayLength length => length.Array,
      IrCollection { Op: not IrCollectionOp.ListOf, Arguments: [var collection, ..] } => collection,
      IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.StrCodeUnitAt or IrIntrinsicOp.StrSubstring } text => text.Arguments[0],
      _ => null
    }, state);
    if (Calls(expression))
      this.ForgetCalled(expression, state);

    if (expression is IrCast { Type.Declaration: IrClassType asked } cast) {
      (this.IsOf(cast.Value, asked, state) ? this._proven : this._unproven).Add(cast);
      this.KnowClass(cast.Value, cast.Type, state);
    }

    if (PlacesOf(expression, this._shared).ToList() is { Count: > 0 } places)
      (places.Any(state.Places.Contains) ? this._known : this._open).Add(expression);
  }

  /// <summary>Walks operands C++ evaluates in any order: none knows what another one shows or may still hold what another one writes.</summary>
  /// <param name="operands">The operands.</param>
  /// <param name="used">The operand the operation throws for where it is <c>null</c>.</param>
  /// <param name="state">What is known in front of them, and then behind them.</param>
  private void Operands(IReadOnlyList<IrExpr> operands, IrExpr? used, State state) {
    if (operands is [var single]) {
      this.Expression(single, state);
      if (used is not null)
        this.Know(used, state);
      return;
    }

    foreach (var operand in operands)
      this.ForgetWritten(operand, state);
    var shown = new HashSet<Place>(ByField.Instance);
    foreach (var operand in operands) {
      var own = state.Copy();
      this.Expression(operand, own);
      shown.UnionWith(own.Places);
    }

    state.Places.UnionWith(shown);
    if (used is not null)
      this.Know(used, state);
    foreach (var operand in operands)
      this.ForgetWritten(operand, state);
  }

  private void Give(IrLocal local, IrExpr? value, State state) {
    var isPresent = value is not null && (this._tested.Contains(local) || this.IsPresent(value, state));
    Forget(local, state);
    if (isPresent)
      this.Know(new IrLocalRef(local), state);
  }

  /// <summary>Walks a block and gives what is known behind it; the variables it declares end with it.</summary>
  /// <param name="block">The block.</param>
  /// <param name="state">What is known in front of it.</param>
  /// <param name="value">The value of a block that has one.</param>
  private State Block(IrBlock block, State state, IrExpr? value = null) {
    var known = block.Statements.Aggregate(state, (before, statement) => this.Statement(statement, before));
    if (value is not null)
      this.Expression(value, known);
    foreach (var declaration in block.Statements.OfType<IrDeclare>())
      Forget(declaration.Local, known);
    return known;
  }

  /// <summary>Walks a statement and gives what is known behind it.</summary>
  private State Statement(IrStmt statement, State state) {
    switch (statement) {
      case IrBlock block:
        return this.Block(block, state);
      case IrIf conditional: {
        var (holds, fails) = this.Condition(conditional.Condition, state);
        var then = this.Block(conditional.Then, holds);
        return then.Meet(conditional.Else is { } otherwise ? this.Block(otherwise, fails) : fails);
      }
      case IrWhile or IrFor or IrDoWhile or IrForEachCollection or IrForEachSequence:
        return this.Loop(statement, state);
      case IrReturn or IrThrow or IrRethrow or IrBreak or IrContinue or IrYieldBreak:
        foreach (var value in IrTree.Expressions(statement))
          this.Expression(value, state);
        return state.Dead();
      case IrDeclare declaration:
        if (declaration.Initializer is { } first)
          this.Expression(first, state);
        this.Give(declaration.Local, declaration.Initializer, state);
        return state;
      case IrAssign assignment:
        this.Expression(assignment.Value, state);
        this.Give(assignment.Local, assignment.Value, state);
        return state;
      case IrGlobalAssign assignment: {
        this.Expression(assignment.Value, state);
        var isPresent = this.IsPresent(assignment.Value, state);
        this.ForgetWritten([new IrBlock([statement])], state);
        if (isPresent)
          this.Know(new IrGlobalRef(assignment.Global), state);
        return state;
      }
      case IrRefStore store:
        this.Expression(store.Value, state);
        ForgetStorage(state);
        return state;
      case IrFieldStore store: {
        this.Operands([store.Target, store.Value], store.Target.Type.IsObject ? store.Target : null, state);
        var isPresent = this.IsPresent(store.Value, state);
        this.ForgetWritten([new IrBlock([statement])], state);
        if (isPresent)
          this.Know(new IrFieldLoad(store.Target, store.Field), state);
        return state;
      }
      case IrStore store:
        this.Operands([store.Array, store.Index, store.Value], store.Array, state);
        return state;
    }

    // The filters of a try run after its body.
    var blocks = IrTree.Blocks(statement);
    if (statement is IrTry)
      this.ForgetWritten(blocks, state);
    foreach (var value in IrTree.Expressions(statement))
      this.Expression(value, state);
    if (blocks.Count == 0)
      return state;

    // A switch and what else holds blocks: each starts from what no block writes, which is what holds behind them.
    this.ForgetWritten([new IrBlock([statement])], state);
    foreach (var block in blocks)
      this.Block(block, state.Copy());
    return state;
  }

  /// <summary>A loop: every pass starts without what one of them writes.</summary>
  private State Loop(IrStmt loop, State state) {
    if (loop is IrForEachCollection or IrForEachSequence)
      this.Expression(IrTree.Expressions(loop)[0], state);
    if (loop is IrForEachCollection { Collection: var collection })
      this.Know(collection, state);

    this.ForgetWritten([new IrBlock([loop])], state);
    this._loops[loop] = (state.Copy(), this._shared);
    var body = IrTree.Blocks(loop)[0];
    if (loop is IrDoWhile { Condition: var last }) {
      this.Block(body, state.Copy());
      this.Condition(last, state.Copy());
      return state;
    }

    if (loop is IrForEachCollection or IrForEachSequence) {
      this.Block(body, state.Copy());
      return state;
    }

    var (holds, fails) = this.Condition(IrTree.Expressions(loop)[0], state.Copy());
    var behind = this.Block(body, holds);
    if (loop is IrFor { Step: var step })
      this.Block(step, Leaves<IrContinue>(body) ? state.Copy() : behind);

    return Leaves<IrBreak>(body) ? state : fails;
  }

  /// <summary>Whether a body has a statement of a kind, those of its inner loops counted as well.</summary>
  private static bool Leaves<T>(IrBlock body) => IrBodies.Statements(body).Any(statement => statement is T);

}
