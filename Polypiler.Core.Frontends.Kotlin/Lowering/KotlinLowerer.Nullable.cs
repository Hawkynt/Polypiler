using System.Collections.Generic;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Kotlin's nullable types (#2363): <c>T?</c> is the IR's optional type of <c>T</c>, <c>null</c> its
/// none. A nullable value used where Kotlin needs its value - an operand, a receiver, an argument of
/// a parameter that is not nullable - is the value it holds: <c>kotlinc</c> compiled the source, so
/// there a smart cast proved it holds one, or the source wrote <c>!!</c>, which throws
/// <c>NullPointerException</c> itself.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The number of the next name of a receiver a safe call binds.</summary>
  private int _safeReceivers;

  /// <summary>The value a nullable value holds where Kotlin uses it as its value; any other value as itself.</summary>
  private IrExpr Value(IrExpr value) {
    if (!value.Type.IsOptional)
      return value;

    if (this._unprovenValues.Contains(value))
      return this.Tested(value);

    var unwrapped = new IrUnwrap(value);
    return this.IsChar(value) ? this.Char(unwrapped) : unwrapped;
  }

  /// <summary>A value where one of a type goes: as it is where the type is nullable, so that a null stays one, else as <see cref="Value"/> gives it.</summary>
  private IrExpr ValueFor(IrExpr value, IrType type) => type.IsOptional ? value : this.Value(value);

  /// <summary>
  /// A value evaluated once where it stands: a local the statement declares, assigned by the node
  /// that is the value. Unlike <see cref="Once"/>, nothing is evaluated before the statement.
  /// </summary>
  private (IrExpr Bind, IrLocal Local) BoundHere(IrExpr value, string name) {
    var local = this.NewLocal(name, value.Type);
    this._pending.Add(new IrDeclare(local, null));
    if (this.IsChar(value))
      this._charLocals.Add(local);

    return (new IrBind(local, value), local);
  }

  /// <summary><c>null</c> as a value of the nullable type expected.</summary>
  private IrExpr Null(KNull literal, IrType? expected)
    => expected is { IsOptional: true } ? new IrNone(expected)
      : throw Refuse(KotlinFrontend.Type, literal, expected is null ? "null where its nullable type is not known: give the variable a type" : $"null where {this.An(expected)} is expected, which is not nullable");

  /// <summary>The nullable type of a value's type: itself where it is one already.</summary>
  private IrType Nullable(IrType type, KNode at)
    => type.IsOptional ? type
      : type.IsOptionalUnderlying ? IrType.Optional(type)
      : throw Refuse(KotlinFrontend.Type, at, $"a nullable {this.Spelled(type)} is outside the imported subset");

  /// <summary>A value as a value of a nullable type: none where it holds none, the value as one that holds it.</summary>
  private static IrExpr AsNullable(IrExpr value, IrType type) => value.Type == type ? value : new IrSome(value);

  /// <summary>The start of the hidden name of the receiver of a safe call, in what runs only where it holds a value.</summary>
  private const string SafeName = "$safe";

  /// <summary>
  /// <c>receiver?.member</c> and <c>receiver?.f(…)</c>: none where the receiver holds none, else the
  /// access of the value it holds as a nullable value. The receiver is evaluated once; the arguments
  /// only where it holds a value.
  /// </summary>
  private IrExpr Safe(KExpression receiver, System.Func<KExpression, KExpression> access, IrType? expected) {
    var lowered = this.Expression(receiver, null);
    if (!lowered.Type.IsOptional)
      return this.Expression(access(receiver), expected);

    var name = $"{SafeName}{this._safeReceivers++}";
    var (bind, local) = this.BoundHere(lowered, "receiver");
    this.Scope.Add(name, new Variable(local, false));
    var saved = new List<IrStmt>(this._pending);
    this._pending.Clear();
    var discarded = this._discarded;
    var accessed = access(new KName(name) { At = receiver.At });
    var value = this.Expression(accessed, expected is { IsOptional: true } ? expected.Underlying : expected);
    // A value of a statement that gives nothing, x?.forEach { … }, needs no variable (#4811).
    var unread = ReferenceEquals(value, Unit) && ReferenceEquals(accessed, this._discarded);
    this._discarded = discarded;
    var needed = new List<IrStmt>(this._pending);
    this._pending.Clear();
    this._pending.AddRange(saved);
    if (needed.Count > 0) {
      // The statements the access needs run only where the receiver holds a value: x?.let { … }.
      if (value.Type == IrType.Void || unread) {
        this._pending.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrIsNone(bind)), new IrBlock(unread ? needed : [.. needed, new IrExprStmt(value)]), null));
        return this.Dropped();
      }

      var nullable = Nullable(value.Type, receiver);
      if (Terminates(needed)) {
        // A body that ends in a jump, x?.let { return it }: the value is none wherever it goes on (#2698).
        this._pending.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrIsNone(bind)), new IrBlock(needed), null));
        return new IrNone(nullable);
      }

      var result = this.NewLocal("safe", nullable);
      this._pending.Add(new IrDeclare(result, new IrNone(nullable)));
      this._pending.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrIsNone(bind)), new IrBlock([.. needed, new IrAssign(result, AsNullable(value, nullable))]), null));
      var given = new IrLocalRef(result);
      if (this.IsUnit(value))
        this._units.Add(given);

      return given;
    }

    if (value.Type == IrType.Void) {
      // A call of no value is a statement: it runs where the receiver holds a value.
      this._pending.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, new IrIsNone(bind)), new IrBlock([new IrExprStmt(value)]), null));
      return this.Dropped();
    }

    var type = Nullable(value.Type, receiver);
    return new IrConditional(new IrIsNone(bind), new IrNone(type), AsNullable(value, type));
  }

  /// <summary>
  /// <c>a ?: b</c>: the value <c>a</c> holds, or <c>b</c> where it holds none, evaluated only then; a
  /// <c>return</c>, <c>break</c> or <c>continue</c> in the place of <c>b</c> jumps.
  /// </summary>
  private IrExpr Elvis(KBinary binary, IrType? expected) {
    var left = this.Expression(binary.Left, expected is { IsOptional: false } and not null && expected.IsOptionalUnderlying ? IrType.Optional(expected) : expected);
    if (this._units.Contains(left) && !left.Type.IsOptional)
      throw Refuse(KotlinFrontend.Function, binary, "the elvis operator after a safe call that gives nothing is outside the imported subset");

    if (!left.Type.IsOptional)
      return left;

    var underlying = left.Type.Underlying!;
    if (binary.Right is KJumpExpression jump) {
      var (bind, local) = this.BoundHere(left, "value");
      // The jump's own statements go to its branch, not before the statement.
      var saved = new List<IrStmt>(this._pending);
      this._pending.Clear();
      var jumps = new List<IrStmt>();
      this.Statement(jump.Jump, jumps);
      this.Flush(jumps);
      this._pending.AddRange(saved);
      this._pending.Add(new IrIf(new IrIsNone(bind), new IrBlock(jumps), null));
      IrExpr held = new IrUnwrap(new IrLocalRef(local)) { IsTested = true };
      return this.IsChar(left) ? this.Char(held) : held;
    }

    // The statements b needs - the body of an inlined also or let - run only where a holds none (#3991).
    var fallback = this.Branch(() => binary.Right is KThrowExpression raise
      ? new IrThrowExpression(underlying, this.Expression(raise.Value, null))
      : this.Expression(binary.Right, expected is { IsOptional: true } ? expected : underlying));
    // Objects of two classes: the nearest supertype both have (#2921), Movie? ?: Show? an Item?.
    if (fallback is not IrThrowExpression && this.SharedSupertype(left.Type, fallback.Type) is { Underlying: { } common } shared && common != underlying) {
      left = this.Coerce(left, shared, binary.Left);
      underlying = common;
      fallback = this.Coerce(fallback, fallback.Type.IsOptional ? shared : common, binary.Right);
    }

    if (fallback.Type.IsOptional && fallback.Type != left.Type)
      throw Refuse(KotlinFrontend.Type, binary, $"the elvis operator of {this.An(left)} and {this.An(fallback)}, whose common type the imported subset does not have");

    if (!fallback.Type.IsOptional)
      fallback = this.Coerce(fallback, underlying, binary.Right);

    var result = new IrCoalesce(left, fallback);
    return this.IsChar(left) ? this.Char(result) : result;
  }

  /// <summary><c>x!!</c>: the value <c>x</c> holds; where it holds none, the throw of a <c>NullPointerException</c>.</summary>
  private IrExpr NotNull(KPostfix postfix, IrType? expected) {
    var value = this.Expression(postfix.Operand, expected is { IsOptional: false } and not null && expected.IsOptionalUnderlying ? IrType.Optional(expected) : expected);
    if (!value.Type.IsOptional)
      return value;

    var result = this.Tested(value);
    return this.IsChar(value) ? this.Char(result) : result;
  }

  /// <summary>The value a nullable value holds, or the throw of a <c>NullPointerException</c>.</summary>
  private IrCoalesce Tested(IrExpr value)
    => new(value, new IrThrowExpression(value.Type.Underlying!, this.NewException(IrExceptionClass.NullReferenceException, new IrStrConst("null"))));

  /// <summary>
  /// <c>requireNotNull(x)</c> and <c>checkNotNull(x)</c> (#4266), with or without the message of a trailing lambda: the value
  /// <c>x</c> holds; where it holds none, the throw of an <c>IllegalArgumentException</c> or an <c>IllegalStateException</c>
  /// with Kotlin's message <c>Required value was null.</c>, or the lambda's, which only the throw evaluates.
  /// </summary>
  private IrExpr RequiredValue(KCall call, IrType? expected) {
    var value = this.Expression(call.Arguments[0], expected is { IsOptional: false } and not null && expected.IsOptionalUnderlying ? IrType.Optional(expected) : expected);
    if (!value.Type.IsOptional)
      return value;

    var result = new IrCoalesce(value, new IrThrowExpression(value.Type.Underlying!, this.RequiredFailure(call)));
    return this.IsChar(value) ? this.Char(result) : result;
  }

  /// <summary><c>requireNotNull(x)</c> and <c>checkNotNull(x)</c> whose value nothing reads: the throw where <c>x</c> holds none, after which Kotlin's smart cast holds it to be a value.</summary>
  private void RequiredStatement(KCall call, List<IrStmt> into) {
    var value = this.Expression(call.Arguments[0], null);
    if (!value.Type.IsOptional) {
      this.Flush(into);
      if (value is not (IrConst or IrLocalRef or IrStrConst or IrConstRef or IrGlobalRef))
        into.Add(new IrExprStmt(value));
      return;
    }

    var failure = this.RequiredFailure(call);
    this.Flush(into);
    into.Add(new IrIf(new IrIsNone(value), new IrBlock([new IrThrow(failure)]), null));
  }

  /// <summary>The exception of a failed <c>requireNotNull</c> or <c>checkNotNull</c>, with Kotlin's message or the trailing lambda's.</summary>
  private IrExpr RequiredFailure(KCall call) {
    var name = ((KName)call.Callee).Name;
    IrExpr message = new IrStrConst("Required value was null.");
    if (call.Trailing is { Parameters.Count: 0, Body: [KExpressionStatement { Expression: var text }] })
      message = this.Text(this.Expression(text, IrType.String), text);
    else if (call.Trailing is not null)
      throw Refuse(KotlinFrontend.Function, call, $"the message of {name} is one expression");

    return this.NewException(name == "requireNotNull" ? IrExceptionClass.ArgumentException : IrExceptionClass.InvalidOperationException, message);
  }

  /// <summary>
  /// <c>==</c>, <c>!=</c>, <c>===</c> and <c>!==</c> where an operand is nullable: two that hold none
  /// are equal, one that holds none differs from one that holds a value, and two values compare as
  /// their type does. Both operands are evaluated, left first.
  /// </summary>
  private IrExpr NullableEquality(IrExpr left, string op, IrExpr right, KNode at) {
    IrExpr equal;
    if (left is IrNone || right is IrNone) {
      var other = left is IrNone ? right : left;
      equal = other is IrNone ? new IrConst(IrType.Bool, 1) : other.Type.IsOptional ? new IrIsNone(other) : new IrConst(IrType.Bool, 0);
    } else if (left.Type.IsOptional && right.Type.IsOptional) {
      var (a, first) = this.BoundHere(left, "left");
      var (b, second) = this.BoundHere(right, "right");
      var same = this.Operator(Held(first), op is "===" or "!==" ? "===" : "==", Held(second), at);
      equal = new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.Equal, new IrIsNone(a), new IrIsNone(b)),
        new IrBinary(IrBinaryOp.LogicalOr, new IrIsNone(new IrLocalRef(first)), same));
    } else {
      // The plain operand is evaluated before the nullable one where it stands first.
      var optional = left.Type.IsOptional;
      var plain = optional ? right : left;
      if (!optional)
        plain = this.Once(plain, "left");

      var (bind, local) = this.BoundHere(optional ? left : right, optional ? "left" : "right");
      var same = optional
        ? this.Operator(Held(local), op is "===" or "!==" ? "===" : "==", plain, at)
        : this.Operator(plain, op is "===" or "!==" ? "===" : "==", Held(local), at);
      equal = new IrBinary(IrBinaryOp.LogicalAnd, new IrUnary(IrUnaryOp.LogicalNot, new IrIsNone(bind)), same);
    }

    return op is "==" or "===" ? equal : new IrUnary(IrUnaryOp.LogicalNot, equal);

    IrExpr Held(IrLocal local) {
      IrExpr held = new IrUnwrap(new IrLocalRef(local)) { IsTested = true };
      return this._charLocals.Contains(local) ? this.Char(held) : held;
    }
  }

  /// <summary>The text of a nullable value: <c>null</c> where it holds none, else the text of its value.</summary>
  private IrExpr NullableText(IrExpr value, KNode at) {
    // A local or a field of one reads the same twice, and needs no local of the function being lowered - a helper's body has none.
    if (value is IrLocalRef or IrFieldLoad { Target: IrLocalRef })
      return new IrConditional(new IrIsNone(value), new IrStrConst("null"), this.Text(this.IsChar(value) ? this.Char(new IrUnwrap(value) { IsTested = true }) : new IrUnwrap(value) { IsTested = true }, at));

    var (bind, local) = this.BoundHere(value, "text");
    IrExpr held = new IrUnwrap(new IrLocalRef(local)) { IsTested = true };
    if (this._charLocals.Contains(local))
      held = this.Char(held);

    return new IrConditional(new IrIsNone(bind), new IrStrConst("null"), this.Text(held, at));
  }

}
