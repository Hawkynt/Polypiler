using System;
using System.Collections.Generic;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.Frontends.JavaScript.Semantics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The operators JavaScript defines on a BigInt and on a Number alike, of a value that is either (#4394): one branch per member, each the
/// rule of its own kind. A comparison goes by the mathematical values (ECMA-262 §7.2.13, §7.2.14), an operator on two such values computes
/// where both hold one kind and throws node's TypeError where they do not (§13.15.3), a step adds a one of the kind it finds (§13.4),
/// and a search compares each element by <c>===</c> or SameValueZero.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>node's message for <c>&gt;&gt;&gt;</c> of two BigInts.</summary>
  public const string UnsignedShiftMessage = "BigInts have no unsigned right shift, use >> instead";

  /// <summary>The function of the module that throws the TypeError of <c>&gt;&gt;&gt;</c> of two BigInts, once it is needed.</summary>
  private string? _unsignedShift;

  /// <summary>The functions that search an array, by its type, the type of the value and whether a NaN is found.</summary>
  private readonly Dictionary<(IrType Items, IrType Value, bool FindsNaN), string> _finds = [];

  /// <summary>By the right operand of the assignment a step is lowered as, the step.</summary>
  private readonly Dictionary<Node, UnionStep> _unionSteps = [];

  /// <summary>A step of a place that is a BigInt or a Number: its direction and the temporary that keeps the value it yields, if that is used.</summary>
  private sealed record UnionStep(UpdateExpression Step, IrLocal? Yielded);

  /// <summary>Whether reading a value again gives the same, whatever is evaluated between that is no effect.</summary>
  private static bool IsSteady(IrExpr value) => value is IrLocalRef or IrConst or IrBigConst or IrStrConst;

  /// <summary>
  /// An operator of <see cref="Plan.UnionTags"/>: both operands evaluated once, the left one first, then a branch per member of each
  /// that is a union.
  /// </summary>
  private IrExpr UnionTags(Operator op, Node left, Node right, JsType result, Node whole) {
    var (a, b) = (this.Evaluate(left), this.Evaluate(right));
    var into = new List<IrStmt>();
    // One operand that is computed is evaluated by the test of its tag; anything more goes into temporaries first.
    var acts = this.Acts(right);
    if (acts && a.Expr is not (IrConst or IrBigConst or IrStrConst) || !(IsSteady(a.Expr) || a.Expr.Type.IsUnion && IsSteady(b.Expr)))
      a = a with { Expr = this.Kept(a.Expr, into) };

    if (!IsSteady(b.Expr) && (!b.Expr.Type.IsUnion || !IsSteady(a.Expr) || into.Count > 0))
      b = b with { Expr = this.Kept(b.Expr, into) };

    var type = result.Ir!;
    IrExpr Pair(Typed first, Typed second) {
      if (IsComparison(op))
        return this.Compared(op, first, second);

      if (first.Type.Kind != second.Type.Kind)
        return this.Mixed(type);

      return op == Operator.UnsignedRightShift && first.Type.Kind == JsKind.BigInt ? this.NoUnsignedShift(type)
        : this.To(this.OnMembers(op, left, first, right, second, whole), type, whole);
    }

    // The operand that is computed is the outer test, and is evaluated by it before the other is read. A variable beside itself is
    // of one kind, and any value but a NaN is equal to itself.
    var tested = (a.Expr, b.Expr) is (IrLocalRef one, IrLocalRef other) && one.Local == other.Local
      ? this.Members(a, member => !IsComparison(op) || member.Expr.Type.IsFloat ? Pair(member, member)
        : new IrConst(IrType.Bool, op is Operator.Inequality or Operator.StrictInequality or Operator.LessThan or Operator.GreaterThan ? 0 : 1))
      : IsSteady(a.Expr) && b.Expr.Type.IsUnion
      ? this.Members(b, second => this.Members(a, first => Pair(first, second)))
      : this.Members(a, first => this.Members(b, second => Pair(first, second)));
    return into.Count == 0 ? tested : new IrBlockValue(new IrBlock(into), tested);
  }

  private static bool IsComparison(Operator op)
    => op is Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality
      or Operator.LessThan or Operator.LessThanOrEqual or Operator.GreaterThan or Operator.GreaterThanOrEqual;

  /// <summary>What a function makes of each member of a value that is a union, or of the value itself.</summary>
  private IrExpr Members(Typed value, Func<Typed, IrExpr> each) => value.Expr.Type.IsUnion ? this.Split(value, each) : each(value);

  /// <summary>An operator on a member of each of two unions, lowered as the operator on two values of that kind is everywhere.</summary>
  private Typed OnMembers(Operator op, Node left, Typed first, Node right, Typed second, Node whole) {
    // The types of the inference, which decided the result: those of the union's members may be wider.
    JsType Member(Node node, Typed member) => types.Whole(node).PartLike(member.Type) ?? member.Type;
    var (hasLeft, hasRight) = (this._substitutes.Remove(left, out var oldLeft), this._substitutes.Remove(right, out var oldRight));
    (this._substitutes[left], this._substitutes[right]) = (first.Expr, second.Expr);
    try {
      return types.WithMembers(left, Member(left, first), right, Member(right, second), () => this.Binary(op, left, right, Coercion.None, whole));
    } finally {
      this._substitutes.Remove(left);
      this._substitutes.Remove(right);
      if (hasLeft)
        this._substitutes[left] = oldLeft!;

      if (hasRight)
        this._substitutes[right] = oldRight!;
    }
  }

  /// <summary>A call of the function of the module that throws the TypeError of <c>&gt;&gt;&gt;</c> of two BigInts.</summary>
  private IrCall NoUnsignedShift(IrType type) {
    if (this._unsignedShift is null) {
      this._unsignedShift = "$noUnsignedShift";
      this.Callbacks.Add(new IrFunction(this._unsignedShift, false, type, [], [], new IrBlock([
        new IrThrow(new IrNew(IrType.Object(IrExceptionClass.NullReferenceException), IrExceptionClass.Constructor(IrExceptionClass.NullReferenceException, 1), [new IrStrConst(UnsignedShiftMessage)]))])));
    }

    return new IrCall(this._unsignedShift, type, []);
  }

  /// <summary>
  /// A comparison of two values, each a BigInt, a Number, a string or a truth value, one of them a BigInt or a Number (ECMA-262 §7.2.13,
  /// §7.2.14, §7.2.15). Both are read more than once.
  /// </summary>
  private IrExpr Compared(Operator op, Typed left, Typed right) {
    if (op is Operator.StrictEquality or Operator.StrictInequality && left.Type.Kind != right.Type.Kind)
      return new IrConst(IrType.Bool, op == Operator.StrictEquality ? 0 : 1);

    // ToNumber of a truth value is 0 or 1.
    Typed Numeric(Typed value) => value.Type.Kind == JsKind.Boolean ? new Typed(new IrConditional(value.Expr, I32(1), I32(0)), JsType.I32) : value;
    (left, right) = (Numeric(left), Numeric(right));
    if (left.Type.Kind == right.Type.Kind)
      return Ordered(op, left.Expr, right.Expr);

    // Beside a Number a string is the Number it spells, beside a BigInt the BigInt (StringToBigInt); one that spells none is unordered.
    IrExpr Parsed(IrExpr text) => new IrIntrinsic(IrIntrinsicOp.ParseNumberEcma, IrType.F64, [text]);
    switch (left.Type.Kind, right.Type.Kind) {
      case (JsKind.String, JsKind.Number):
        return Ordered(op, Parsed(left.Expr), right.Expr);
      case (JsKind.Number, JsKind.String):
        return Ordered(op, left.Expr, Parsed(right.Expr));
      case (JsKind.BigInt, _):
        return this.BigOrdered(op, left.Expr, right);
      default:
        return this.BigOrdered(Turned(op), right.Expr, left);
    }
  }

  /// <summary>The operator that says of two operands the other way round what the operator says of them.</summary>
  private static Operator Turned(Operator op) => op switch {
    Operator.LessThan => Operator.GreaterThan,
    Operator.LessThanOrEqual => Operator.GreaterThanOrEqual,
    Operator.GreaterThan => Operator.LessThan,
    Operator.GreaterThanOrEqual => Operator.LessThanOrEqual,
    _ => op
  };

  /// <summary>A comparison of a BigInt with a Number or a string, by the mathematical values.</summary>
  private IrExpr BigOrdered(Operator op, IrExpr big, Typed other) {
    // An integer is a BigInt exactly, and so is a literal text that spells one.
    if (other.Expr.Type.IsInteger)
      return Ordered(op, big, other.Expr);

    if (other.Expr is IrStrConst { Value: var spelled })
      return BigIntOf(spelled) is { } value ? Ordered(op, big, BigNumber(value)) : new IrConst(IrType.Bool, op == Operator.Inequality ? 1 : 0);

    var order = this.Helper(other.Type.Kind == JsKind.String ? JsHelpers.BigTextOrder : JsHelpers.BigOrder, IrType.I32, Convert(big, IrType.BigInt),
      other.Type.Kind == JsKind.String ? other.Expr : Convert(other.Expr, IrType.F64));
    // The order is -1, 0 or 1, and 2 where there is none.
    return op switch {
      Operator.Equality => new IrBinary(IrBinaryOp.Equal, order, I32(0)),
      Operator.Inequality => new IrBinary(IrBinaryOp.NotEqual, order, I32(0)),
      Operator.LessThan => new IrBinary(IrBinaryOp.Equal, order, I32(-1)),
      Operator.LessThanOrEqual => new IrBinary(IrBinaryOp.LessOrEqual, order, I32(0)),
      Operator.GreaterThan => new IrBinary(IrBinaryOp.Equal, order, I32(1)),
      // Bit 1 is set in -1 and in 2, and clear in 0 and in 1.
      _ => new IrBinary(IrBinaryOp.Equal, new IrBinary(IrBinaryOp.And, order, I32(2)), I32(0))
    };
  }

  /// <summary>A comparison of two values whose types hold integers or doubles, in a type that holds both exactly; a double is never beside a BigInt.</summary>
  private static IrBinary Ordered(Operator op, IrExpr left, IrExpr right) {
    static bool Fits64(IrType type) => type is { IsInteger: true, IsLong: false } || type == IrType.I64;
    static bool IsBig(IrType type) => type.IsBigInt || type.IsLong;
    var (a, b) = (left.Type, right.Type);
    var type = a == b && !a.IsEnum ? a
      : IsBig(a) || IsBig(b) ? (Fits64(a) && Fits64(b) ? IrType.I64 : IrType.BigInt)
      : IrType.F64;
    return new IrBinary(Operation(op), Convert(left, type), Convert(right, type));
  }

  /// <summary>
  /// <c>++</c> or <c>--</c> of a place that is a BigInt or a Number, lowered as the compound assignment of a one, which evaluates the
  /// place once whatever it is; the value of the place before or after is kept where the step is used as a value.
  /// </summary>
  private IrExpr? StepUnion(UpdateExpression step, List<IrStmt> into, bool used) {
    if (!types.Of(step.Argument).IsBigOrNumber)
      return null;

    IrLocal? yielded = null;
    if (used) {
      yielded = new IrLocal($"$t{this._locals.Count}", types.Of(step.Argument).Ir!);
      this._locals.Add(yielded);
      this._bound.Add(yielded);
    }

    var one = new NumericLiteral(1, "1") { Range = step.Range, Location = step.Location };
    this._unionSteps[one] = new UnionStep(step, yielded);
    try {
      var op = step.Operator == Operator.Increment ? Operator.AdditionAssignment : Operator.SubtractionAssignment;
      this.Effect(new AssignmentExpression(op, step.Argument, one) { Range = step.Range, Location = step.Location }, into);
    } finally {
      this._unionSteps.Remove(one);
    }

    return yielded is null ? null : new IrLocalRef(yielded);
  }

  /// <summary>The value a step leaves in its place: the member the place holds, one further; the place is the left operand of the assignment.</summary>
  private Typed Stepped(UnionStep step, Node place) {
    var value = this.Evaluate(place);
    var union = value.Expr.Type;
    // A step leaves the range of a member of 64 or 32 bits, which a place whose element type nothing widened keeps.
    if (JsType.Of(union).Parts is not { Big.Ir.IsBigInt: true, Number.Float: 64 })
      throw this.Unsupported(step.Step, $"{(step.Step.Operator == Operator.Increment ? "++" : "--")} on {value.Type.Describe()} of the type {JsType.Spell(union)}");

    if (step is { Yielded: { } before, Step.Prefix: false })
      value = value with { Expr = new IrBind(before, value.Expr) };

    var op = step.Step.Operator == Operator.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract;
    var next = this.Split(value, member => {
      var one = member.Type.Kind == JsKind.BigInt ? (IrExpr)new IrBigConst(1) : new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 1));
      return new IrUnionOf(union, MemberOf(union, member.Expr.Type), new IrBinary(op, member.Expr, one));
    });
    return value with { Expr = step is { Yielded: { } after, Step.Prefix: true } ? new IrBind(after, next) : next };
  }

  /// <summary>
  /// <c>indexOf</c> or <c>includes</c> where the elements or the value are BigInts and Numbers both, and <see langword="null"/> where
  /// neither is: a call of a function of the module, which compares each element with the value by its tag.
  /// </summary>
  private IrExpr? UnionSearch(CallExpression call, string method, MemberExpression member) {
    if (call.Arguments is not [not SpreadElement and var sought] || types.Of(member.Object) is not { Kind: JsKind.Array, IsPlain: true, Element: { } element } array
        || !element.IsBigOrNumber && !types.Of(sought).IsBigOrNumber)
      return null;

    static bool Searches(JsType type) => type.IsBigOrNumber || type is { Kind: JsKind.BigInt or JsKind.Number, IsAbsent: false };
    if (!Searches(element) || !Searches(types.Of(sought)))
      throw this.Unsupported(call, $"{method} of {types.Of(sought).Describe()} in an array of {element.Describe()}");

    var items = array.IsGrowable ? this.Listed(member.Object, array.Ir!) : this.Array(member.Object);
    var value = this.Expression(sought);
    var found = new IrCall(this.Find(items.Type, value.Type, method == "includes"), IrType.I32, [items, value]);
    return method == "includes" ? new IrBinary(IrBinaryOp.GreaterOrEqual, found, I32(0)) : found;
  }

  /// <summary>The function of the module that gives the index of the first element equal to a value, or -1: by <c>===</c>, or by SameValueZero, to which a NaN is a NaN.</summary>
  private string Find(IrType items, IrType value, bool findsNaN) {
    if (this._finds.TryGetValue((items, value, findsNaN), out var known))
      return known;

    var name = this._finds[(items, value, findsNaN)] = $"$find{this._finds.Count}";
    var (list, sought, at, element) = (new IrLocal("l", items), new IrLocal("v", value), new IrLocal("i", IrType.I32), new IrLocal("e", items.Element!));
    IrExpr Ref(IrLocal local) => new IrLocalRef(local);
    IrExpr Equal(Typed first, Typed second) {
      var same = this.Compared(Operator.StrictEquality, first, second);
      static IrExpr NaN(IrExpr of) => new IrBinary(IrBinaryOp.NotEqual, of, of);
      return findsNaN && first.Expr.Type.IsFloat && second.Expr.Type.IsFloat
        ? new IrBinary(IrBinaryOp.LogicalOr, same, new IrBinary(IrBinaryOp.LogicalAnd, NaN(first.Expr), NaN(second.Expr)))
        : same;
    }

    this.Callbacks.Add(new IrFunction(name, false, IrType.I32, [list, sought], [at, element], new IrBlock([
      new IrDeclare(at, I32(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, Ref(at), items.IsList ? ListOp(IrCollectionOp.ListCount, items, Ref(list)) : new IrArrayLength(Ref(list))), new IrBlock([
        new IrDeclare(element, items.IsList ? ListOp(IrCollectionOp.ListGet, items, Ref(list), Ref(at)) : new IrArrayLoad(Ref(list), Ref(at))),
        new IrIf(this.Members(new Typed(Ref(element), JsType.Of(items.Element!)), one => this.Members(new Typed(Ref(sought), JsType.Of(value)), other => Equal(one, other))),
          new IrBlock([new IrReturn(Ref(at))]), null),
        new IrAssign(at, new IrBinary(IrBinaryOp.Add, Ref(at), I32(1)))
      ])),
      new IrReturn(I32(-1))
    ])));
    return name;
  }

}
