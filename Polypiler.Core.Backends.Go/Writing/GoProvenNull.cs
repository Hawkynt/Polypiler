using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// Which reads of a string, an array, an object (#3855) or an optional value (#4229) of a function are known not to give <c>null</c> (#2965): behind a
/// test for <c>null</c>, or behind a read that would have trapped on it. A place is a variable, a field of a
/// variable, a global, or the element of an array of strings or of arrays (#4523) in one of these at an index of variables and
/// constants (#3123); what may write it takes the knowledge away again: an assignment, a store to the field
/// of any object, to an element of any such array, and for all but variables every call. A loop starts without what it writes itself, so one
/// walk is enough. A variable a lambda reads or a reference is bound to is never known.
/// </summary>
internal sealed class GoProvenNull {

  /// <summary>A place: a variable, a field of the object a variable holds, or a global by its name; with an index an element of the array there.</summary>
  private readonly record struct Place(IrLocal? Local, Identity Field, string? Global, IrExpr? Index = null) {

    /// <summary>Whether a call may write the place.</summary>
    public bool IsShared => this.Field.Of is not null || this.Global is not null || this.Index is not null;

    /// <summary>Whether the place is another one when a variable changes.</summary>
    public bool Names(IrLocal local) => this.Local == local || (this.Index is { } index && IrTree.Nodes(index).Any(node => node is IrLocalRef read && read.Local == local));

  }

  /// <summary>A field as itself, not by its value: two classes may have fields that are written alike.</summary>
  private readonly struct Identity(IrField? field) : IEquatable<Identity> {

    public IrField? Of { get; } = field;

    public bool Equals(Identity other) => ReferenceEquals(this.Of, other.Of);

    public override bool Equals(object? obj) => obj is Identity other && this.Equals(other);

    public override int GetHashCode() => this.Of is null ? 0 : RuntimeHelpers.GetHashCode(this.Of);

  }

  /// <summary>What is known at a point of a function: the places that hold a value; everything where no path leads.</summary>
  private sealed class State(IEnumerable<Place> places, bool isDead) {

    public HashSet<Place> Places { get; } = [.. places];

    public bool IsDead { get; } = isDead;

    public State Copy() => new(this.Places, this.IsDead);

    public State Dead() => new(this.Places, true);

    /// <summary>What two paths that meet both know.</summary>
    public State Meet(State other) => this.IsDead ? other.Copy() : other.IsDead ? this.Copy() : new(this.Places.Intersect(other.Places), false);

  }

  private readonly HashSet<IrExpr> _proven = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<IrExpr> _open = new(ReferenceEqualityComparer.Instance);
  private HashSet<IrLocal> _captured = [];

  /// <summary>Whether a read is known to give a value wherever the module has the node; a node the walk has not seen is not.</summary>
  public bool Contains(IrExpr read) => this._proven.Contains(read) && !this._open.Contains(read);

  /// <summary>Walks a function.</summary>
  public void Add(IrFunction function) {
    this._captured = [.. IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Captures), .. IrReferences.Bound(function)];
    this.Block(function.Body, new([], false));
  }

  private static bool IsTracked(IrType type) => type.IsString || type.IsArray || type.IsObject || type.IsOptional;

  /// <summary>Whether a node may run code that writes a field or a global.</summary>
  private static bool Calls(IrExpr node) => node is IrCall or IrMethodCall or IrInvoke or IrNew or IrSequence or IrCursor or IrAwait or IrAsync or IrHost or IrForeignCall or IrBlockValue or IrGenericEquals or IrGenericCompare;

  /// <summary>Whether evaluating an expression writes no place.</summary>
  private static bool IsQuiet(IrExpr expression) => !IrTree.Nodes(expression).Any(node => Calls(node) || node is IrBind);

  /// <summary>The places an expression reads its value from: one, two for an assignment that is a value, none for any other.</summary>
  private IEnumerable<Place> PlacesOf(IrExpr value) => value switch {
    IrLocalRef { Local: var local } when !this._captured.Contains(local) => [new Place(local, default, null)],
    IrFieldLoad { Target: IrLocalRef { Local: var holder }, Field: var field } when !this._captured.Contains(holder) => [new Place(holder, new(field), null)],
    IrGlobalRef { Global: var global } => [new Place(null, default, global.Name)],
    IrBind { Local: var bound } bind when !this._captured.Contains(bound) => [new Place(bound, default, null), .. this.PlacesOf(bind.Value)],
    IrBlockValue block => this.PlacesOf(block.Value),
    IrArrayLoad { Type: { IsString: true } or { IsArray: true }, Index: var index } load when IrTree.Nodes(index).All(node => node is IrLocalRef or IrConst or IrConvert or IrUnary or IrBinary)
      => this.PlacesOf(load.Array).Where(place => place.Index is null).Select(place => place with { Index = index }),
    IrCollection { Type.IsArray: true, Op: IrCollectionOp.ListGet or IrCollectionOp.MapGet, Arguments: [var held, var key] } when IrTree.Nodes(key).All(node => node is IrLocalRef or IrConst or IrStrConst or IrConvert or IrUnary or IrBinary)
      => this.PlacesOf(held).Where(place => place.Index is null).Select(place => place with { Index = key }),
    _ => []
  };

  /// <summary>The object an expression traps without, <c>null</c> for any other expression.</summary>
  private static IrExpr? HolderOf(IrExpr expression) => expression switch {
    IrFieldLoad { Target: { Type.IsObject: true } target } => target,
    IrMethodCall { Target: { Type.IsObject: true } target } => target,
    _ => null
  };

  /// <summary>
  /// Knows the object a field was read of or a method was called on. A call may have written every place but a
  /// variable, and an operand behind the object may have written that one.
  /// </summary>
  private void KnowHolder(IrExpr expression, State state) {
    if (HolderOf(expression) is not { } holder || IrTree.Nodes(expression).Any(node => node is IrBind or IrStep or IrBlockValue))
      return;

    var isQuiet = IsQuiet(expression);
    state.Places.UnionWith(this.PlacesOf(holder).Where(place => isQuiet || !place.IsShared));
  }

  private void Know(IrExpr value, State state) {
    if (IsTracked(value.Type))
      state.Places.UnionWith(this.PlacesOf(value));
  }

  private static void ForgetLocal(IrLocal local, State state) => state.Places.RemoveWhere(place => place.Names(local));

  private static void ForgetField(IrField field, State state) => state.Places.RemoveWhere(place => ReferenceEquals(place.Field.Of, field));

  private static void ForgetGlobal(IrGlobal global, State state) => state.Places.RemoveWhere(place => place.Global == global.Name);

  /// <summary>Forgets every element: the array of a store may be the one of any place. No operation of the library writes a string or a row.</summary>
  private static void ForgetElements(IrStore store, State state) {
    if (store.Value.Type is { IsString: true } or { IsArray: true })
      state.Places.RemoveWhere(place => place.Index is not null);
  }

  /// <summary>Forgets every element where an operation gives a list or a map other arrays at a place it has (#4528); one added at its end moves none.</summary>
  private static void ForgetHeld(IrExpr node, State state) {
    if (node is IrCollection operation && Moves(operation.Op) && operation.Arguments[0].Type.Element is { IsArray: true })
      state.Places.RemoveWhere(place => place.Index is not null);
  }

  private static bool Moves(IrCollectionOp op) => op is IrCollectionOp.ListSet or IrCollectionOp.ListInsert or IrCollectionOp.ListRemoveAt or IrCollectionOp.ListRemoveLast or IrCollectionOp.ListClear
    or IrCollectionOp.MapPut or IrCollectionOp.MapRemove or IrCollectionOp.MapClear;

  private static void ForgetShared(State state) => state.Places.RemoveWhere(place => place.IsShared);

  /// <summary>Whether a value just walked is never <c>null</c>, whatever the module does.</summary>
  private bool IsValue(IrExpr value) => value switch {
    IrStrConst or IrConstRef or IrNewArray or IrIntrinsic { Type.IsOptional: false } or IrNew or IrSome => true,
    IrCast cast => this.IsValue(cast.Value),
    IrCollection { Op: IrCollectionOp.ListCopyToArray } => true,
    IrConditional choice => this.IsValue(choice.WhenTrue) && this.IsValue(choice.WhenFalse),
    IrBind bind => this.IsValue(bind.Value),
    IrBlockValue block => this.IsValue(block.Value),
    _ => this.Contains(value)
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
      case IrConditional choice: {
        var (chosen, other) = this.Condition(choice.Condition, state);
        var (first, firstFails) = this.Condition(choice.WhenTrue, chosen);
        var (second, secondFails) = this.Condition(choice.WhenFalse, other);
        return (first.Meet(second), firstFails.Meet(secondFails));
      }
      case IrBlockValue block:
        return this.Condition(block.Value, this.Block(block.Body, state.Copy()));
      case IrIsNull test: {
        this.Expression(test.Value, state);
        var given = state.Copy();
        this.Know(test.Value, given);
        return (state.Copy(), given);
      }
      // The test of an optional for any missing value it may hold; one for null alone leaves undefined.
      case IrIsNone { Value: var optional, Missing: var missing } when missing == IrMissing.None || missing == optional.Type.Missing: {
        this.Expression(optional, state);
        var given = state.Copy();
        this.Know(optional, given);
        return (state.Copy(), given);
      }
      // The null test of an object (#3855).
      case IrReferenceEquals { Left: var left, Right: var right } when left is IrNull != right is IrNull && (left is IrNull ? right : left) is { Type.IsObject: true } tested: {
        this.Expression(tested, state);
        var given = state.Copy();
        this.Know(tested, given);
        return (state.Copy(), given);
      }
      default:
        this.Expression(condition, state);
        return (state.Copy(), state.Copy());
    }
  }

  private static void Become(State state, State other) {
    state.Places.Clear();
    state.Places.UnionWith(other.Places);
  }

  /// <summary>Walks an expression in the order it is evaluated, changing what is known on the way.</summary>
  private void Expression(IrExpr expression, State state) {
    switch (expression) {
      case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } or IrUnary { Op: IrUnaryOp.LogicalNot } or IrIsNull or IrIsNone { Missing: IrMissing.None }: {
        var (holds, fails) = this.Condition(expression, state);
        Become(state, holds.Meet(fails));
        return;
      }
      case IrConditional choice: {
        var (chosen, other) = this.Condition(choice.Condition, state);
        this.Expression(choice.WhenTrue, chosen);
        this.Expression(choice.WhenFalse, other);
        Become(state, chosen.Meet(other));
        return;
      }
      case IrCoalesce coalesce: {
        this.Expression(coalesce.Value, state);
        var fallback = state.Copy();
        this.Expression(coalesce.Fallback, fallback);
        Become(state, state.Meet(fallback));
        return;
      }
      case IrBind bind:
        this.Expression(bind.Value, state);
        this.Written(bind.Local, bind.Value, state);
        return;
      case IrBlockValue block:
        Become(state, this.Block(block.Body, state.Copy()));
        this.Expression(block.Value, state);
        return;
      case IrLambda lambda:
        this.Block(lambda.Body, new([], false));
        return;
    }

    foreach (var operand in IrTree.Operands(expression))
      this.Expression(operand, state);

    if (expression is IrLocalRef or IrFieldLoad or IrGlobalRef or IrArrayLoad or IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.MapGet } && IsTracked(expression.Type))
      (this.PlacesOf(expression).Any(state.Places.Contains) ? this._proven : this._open).Add(expression);

    if (Calls(expression))
      ForgetShared(state);

    ForgetHeld(expression, state);

    if (expression is IrStep { Target: IrLocalRef stepped })
      ForgetLocal(stepped.Local, state);

    // What traps on null has a value behind it; an operand evaluated later may have written the place again.
    IReadOnlyList<IrExpr> read = expression switch {
      IrArrayLoad load => [load.Array],
      IrArrayLength length => [length.Array],
      IrUnwrap unwrap => [unwrap.Value],
      IrIntrinsic { Op: not (IrIntrinsicOp.StrEquals or IrIntrinsicOp.ArrayOf) } operation => operation.Arguments,
      _ => []
    };
    if (IrTree.Operands(expression).All(IsQuiet))
      foreach (var value in read)
        this.Know(value, state);

    this.KnowHolder(expression, state);
  }

  private void Written(IrLocal local, IrExpr? value, State state) {
    ForgetLocal(local, state);
    if (value is not null && IsTracked(local.Type) && !this._captured.Contains(local) && this.IsValue(value))
      state.Places.Add(new(local, default, null));
  }

  private State Block(IrBlock block, State state) => block.Statements.Aggregate(state, (known, statement) => this.Statement(statement, known));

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
      case IrReturn or IrYieldBreak or IrThrow or IrRethrow or IrBreak or IrContinue:
        foreach (var value in IrTree.Expressions(statement))
          this.Expression(value, state);

        return state.Dead();
    }

    // The filters of a try run after its body.
    if (statement is IrTry)
      Forget(IrTree.Blocks(statement), state);

    foreach (var value in IrTree.Expressions(statement))
      this.Expression(value, state);

    switch (statement) {
      case IrDeclare declaration:
        this.Written(declaration.Local, declaration.Initializer, state);
        return state;
      case IrAssign assignment:
        this.Written(assignment.Local, assignment.Value, state);
        return state;
      case IrGlobalAssign assignment:
        ForgetGlobal(assignment.Global, state);
        if (this.IsValue(assignment.Value))
          this.Know(new IrGlobalRef(assignment.Global), state);

        return state;
      // The consumer runs before what follows a yield.
      case IrRefStore or IrYield or IrYieldFrom:
        ForgetShared(state);
        return state;
      case IrFieldStore store:
        ForgetField(store.Field, state);
        if (IsQuiet(store.Target) && IsQuiet(store.Value))
          this.Know(store.Target, state);

        if (this.IsValue(store.Value))
          this.Know(new IrFieldLoad(store.Target, store.Field), state);

        return state;
      case IrStore store:
        ForgetElements(store, state);
        if (IsQuiet(store.Index) && IsQuiet(store.Value)) {
          this.Know(store.Array, state);
          if (this.IsValue(store.Value))
            this.Know(new IrArrayLoad(store.Array, store.Index), state);
        }

        return state;
    }

    // A switch and what else holds blocks: each starts from what no block writes, which is what holds behind them.
    var blocks = IrTree.Blocks(statement);
    if (blocks.Count == 0)
      return state;

    Forget(blocks, state);
    foreach (var block in blocks)
      this.Block(block, state.Copy());

    return state;
  }

  /// <summary>A loop: every pass starts without what one of them writes.</summary>
  private State Loop(IrStmt loop, State state) {
    foreach (var value in loop is IrForEachCollection or IrForEachSequence ? IrTree.Expressions(loop) : [])
      this.Expression(value, state);

    Forget([new IrBlock([loop])], state);
    var condition = loop switch {
      IrWhile { Condition: var test } => test,
      IrFor { Condition: var test } => test,
      IrDoWhile { Condition: var test } => test,
      _ => null
    };
    if (loop is IrDoWhile || condition is null) {
      foreach (var block in IrTree.Blocks(loop))
        this.Block(block, state.Copy());

      if (condition is not null)
        this.Condition(condition, state.Copy());

      return state;
    }

    var (holds, fails) = this.Condition(condition, state.Copy());
    var body = this.Block(IrTree.Blocks(loop)[0], holds);
    if (loop is IrFor { Step: var step })
      this.Block(step, Leaves<IrContinue>(IrTree.Blocks(loop)[0]) ? state.Copy() : body);

    return Leaves<IrBreak>(IrTree.Blocks(loop)[0]) ? state : fails;
  }

  /// <summary>Whether a body has a statement of a kind, those of its inner loops counted as well.</summary>
  private static bool Leaves<T>(IrBlock body) => Statements(body).Any(statement => statement is T);

  /// <summary>Forgets every place the statements of blocks may write.</summary>
  private static void Forget(IReadOnlyList<IrBlock> blocks, State state) {
    foreach (var statement in blocks.SelectMany(Statements)) {
      switch (statement) {
        case IrDeclare declaration:
          ForgetLocal(declaration.Local, state);
          break;
        case IrAssign assignment:
          ForgetLocal(assignment.Local, state);
          break;
        case IrFieldStore store:
          ForgetField(store.Field, state);
          break;
        case IrGlobalAssign assignment:
          ForgetGlobal(assignment.Global, state);
          break;
        case IrStore store:
          ForgetElements(store, state);
          break;
        case IrRefStore:
          ForgetShared(state);
          break;
        case IrForEachCollection loop:
          foreach (var variable in new[] { loop.Element, loop.Value }.OfType<IrLocal>())
            ForgetLocal(variable, state);

          break;
        case IrForEachSequence loop:
          ForgetLocal(loop.Element, state);
          ForgetShared(state);
          break;
        case IrYield or IrYieldFrom:
          ForgetShared(state);
          break;
      }

      foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes)) {
        if (node is IrBind bind)
          ForgetLocal(bind.Local, state);

        if (node is IrStep { Target: IrLocalRef stepped })
          ForgetLocal(stepped.Local, state);

        if (Calls(node))
          ForgetShared(state);

        ForgetHeld(node, state);
      }
    }
  }

  /// <summary>Every statement of a block and of the blocks in it, those of its block values as well.</summary>
  internal static IEnumerable<IrStmt> Statements(IrBlock body) {
    foreach (var statement in body.Statements) {
      if (statement is not IrBlock)
        yield return statement;

      foreach (var inner in GoBlockValues.Blocks(statement).SelectMany(Statements))
        yield return inner;
    }
  }

}
