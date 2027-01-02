using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript.Semantics;

/// <summary>
/// The BigInt of a variant (#4184): the operators of ECMA-262 §6.1.6.2 on two BigInts, the TypeError of a BigInt beside a value
/// of another kind (§13.15.3 ApplyStringOrNumericBinaryOperator, "If Type(lnum) is not Type(rnum), throw a TypeError"), and the
/// comparisons across the kinds by the mathematical values (§7.2.13 IsLessThan, §7.2.14 IsLooselyEqual), a string read by
/// StringToBigInt (§7.1.14). A zero divisor, a negative exponent and a shift beyond any memory are the RangeErrors JavaScript
/// throws, the IR's <see cref="IrExceptionClass.ArithmeticException"/>.
/// </summary>
public static partial class JsHelpers {

  /// <summary><c>- * / % **</c> of two operands either of which may be a BigInt, by the codes 0 to 4: a variant.</summary>
  public const string BigArithmetic = "PlyJsBigArith";

  /// <summary><c>&amp; | ^ &lt;&lt; &gt;&gt;</c> of two operands either of which may be a BigInt, by the codes 0 to 4: a variant.</summary>
  public const string BigBits = "PlyJsBigBits";

  /// <summary>The unary <c>-</c> of an operand that may be a BigInt: a variant.</summary>
  public const string BigNegate = "PlyJsBigNeg";

  /// <summary><c>~</c> of an operand that may be a BigInt: a variant.</summary>
  public const string BigBitNot = "PlyJsBigBitNot";

  /// <summary>BigInt::toString of radix 10: the decimal digits, after a minus sign for a negative value.</summary>
  public const string BigText = "PlyJsBigText";

  /// <summary>StringToBigInt (§7.1.14): the BigInt a string spells, or <c>undefined</c> where it spells none.</summary>
  public const string BigOfText = "PlyJsBigOfText";

  /// <summary>The order of a BigInt and a Number by their mathematical values: -1, 0 or 1, and 2 where the Number is a NaN.</summary>
  public const string BigOrder = "PlyJsBigOrder";

  /// <summary>The order of two primitives one of which is a BigInt: -1, 0 or 1, and 2 where JavaScript's comparison is undefined.</summary>
  public const string BigCompare = "PlyJsBigCompare";

  /// <summary>The order of a BigInt and the BigInt a string spells (#4394): -1, 0 or 1, and 2 where it spells none.</summary>
  public const string BigTextOrder = "PlyJsBigTextOrder";

  /// <summary>The message of the TypeError of a BigInt beside a value of another kind, node's own.</summary>
  public const string MixedMessage = "Cannot mix BigInt and other types, use explicit conversions";

  /// <summary>The message of the TypeError of ToNumber of a BigInt, node's own.</summary>
  public const string NumberOfBigMessage = "Cannot convert a BigInt value to a number";

  /// <summary>The message of the RangeError of a BigInt divided by 0n, node's own.</summary>
  public const string DivisionMessage = "Division by zero";

  /// <summary>The message of the RangeError of a negative exponent of a BigInt, node's own.</summary>
  public const string ExponentMessage = "Exponent must be non-negative";

  /// <summary>The message of the RangeError of a BigInt shifted beyond any memory, node's own.</summary>
  public const string SizeMessage = "Maximum BigInt size exceeded";

  /// <summary>The bits a BigInt of JavaScript has at most: a shift of a BigInt other than 0n by as many to the left needs one more, and one by more to the right leaves its sign.</summary>
  private const int ShiftLimit = 1 << 30;

  private static IrStmt Thrown(IrClassType exception, string message)
    => new IrThrow(new IrNew(IrType.Object(exception), IrExceptionClass.Constructor(exception, 1), [new IrStrConst(message)]));

  /// <summary>Throws JavaScript's <c>TypeError</c> with a message.</summary>
  private static IrStmt TypeError(string message) => Thrown(IrExceptionClass.NullReferenceException, message);

  /// <summary>Throws JavaScript's <c>RangeError</c> with a message.</summary>
  private static IrStmt RangeError(string message) => Thrown(IrExceptionClass.ArithmeticException, message);

  private static IrExpr Big(long value) => new IrBigConst(value);

  private static IrExpr Binary(IrBinaryOp op, IrExpr left, IrExpr right) => new IrBinary(op, left, right);

  private static IrExpr Equal(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Equal, left, right);

  /// <summary>
  /// <see cref="BigArithmetic"/>: both operands to primitives; two BigInts by BigInt::subtract, multiply, divide (toward zero),
  /// remainder (of the dividend's sign) and exponentiate; a BigInt beside any other value the TypeError; else the Numbers of
  /// <see cref="Arithmetic"/>.
  /// </summary>
  private static IrFunction BuildBigArithmetic() {
    var (code, a, b) = (Local("op", IrType.I32), Local("a", IrType.Variant), Local("b", IrType.Variant));
    var (pa, pb, ta, tb) = (Local("pa", IrType.Variant), Local("pb", IrType.Variant), Local("ta", IrType.I32), Local("tb", IrType.I32));
    var (x, y, power, result) = (Local("x", IrType.BigInt), Local("y", IrType.BigInt), Local("p", IrType.BigInt), Local("r", IrType.BigInt));
    IrExpr Code(int value) => Equal(Ref(code), I32(value));
    IrStmt Made(IrExpr value) => Return(Box(IrVariantTag.BigInt, value));
    return Function(BigArithmetic, IrType.Variant, [code, a, b],
      Declare(pa, Call(ToPrimitive, IrType.Variant, Ref(a))),
      Declare(pb, Call(ToPrimitive, IrType.Variant, Ref(b))),
      Declare(ta, TagOf(Ref(pa))),
      Declare(tb, TagOf(Ref(pb))),
      If(All2(Is(ta, IrVariantTag.BigInt), Is(tb, IrVariantTag.BigInt)),
        Declare(x, Payload(pa, IrVariantTag.BigInt)),
        Declare(y, Payload(pb, IrVariantTag.BigInt)),
        If(Code(0), Made(Binary(IrBinaryOp.Subtract, Ref(x), Ref(y)))),
        If(Code(1), Made(Binary(IrBinaryOp.Multiply, Ref(x), Ref(y)))),
        If(All2(Binary(IrBinaryOp.Less, Ref(code), I32(4)), Equal(Ref(y), Big(0))), RangeError(DivisionMessage)),
        If(Code(2), Made(Binary(IrBinaryOp.Divide, Ref(x), Ref(y)))),
        If(Code(3), Made(Binary(IrBinaryOp.Remainder, Ref(x), Ref(y)))),
        If(Binary(IrBinaryOp.Less, Ref(y), Big(0)), RangeError(ExponentMessage)),
        // Square and multiply over the bits of the exponent.
        Declare(power, Ref(x)),
        Declare(result, Big(1)),
        new IrWhile(Binary(IrBinaryOp.Greater, Ref(y), Big(0)), new IrBlock([
          If(Binary(IrBinaryOp.NotEqual, Binary(IrBinaryOp.And, Ref(y), Big(1)), Big(0)), Assign(result, Binary(IrBinaryOp.Multiply, Ref(result), Ref(power)))),
          Assign(y, Binary(IrBinaryOp.ShiftRight, Ref(y), I32(1))),
          If(Binary(IrBinaryOp.Greater, Ref(y), Big(0)), Assign(power, Binary(IrBinaryOp.Multiply, Ref(power), Ref(power))))
        ])),
        Made(Ref(result))),
      If(Any(Is(ta, IrVariantTag.BigInt), Is(tb, IrVariantTag.BigInt)), TypeError(MixedMessage)),
      Return(Box(IrVariantTag.F64, Call(Arithmetic, IrType.F64, Ref(code), Ref(pa), Ref(pb)))));
  }

  /// <summary>
  /// <see cref="BigBits"/>: both operands to primitives; two BigInts by the operators of their two's complements, and a shift by a
  /// count of either sign, the other way for a negative one: a count beyond <see cref="ShiftLimit"/> leaves the sign to the right
  /// and one from it on is the RangeError to the left, unless the value is 0n. A BigInt beside any other value is the TypeError; else the Numbers
  /// of <see cref="Bits"/>.
  /// </summary>
  private static IrFunction BuildBigBits() {
    var (code, a, b) = (Local("op", IrType.I32), Local("a", IrType.Variant), Local("b", IrType.Variant));
    var (pa, pb, ta, tb) = (Local("pa", IrType.Variant), Local("pb", IrType.Variant), Local("ta", IrType.I32), Local("tb", IrType.I32));
    var (x, y, left, count) = (Local("x", IrType.BigInt), Local("y", IrType.BigInt), Local("k", IrType.BigInt), Local("n", IrType.I32));
    IrExpr Code(int value) => Equal(Ref(code), I32(value));
    IrStmt Made(IrExpr value) => Return(Box(IrVariantTag.BigInt, value));
    return Function(BigBits, IrType.Variant, [code, a, b],
      Declare(pa, Call(ToPrimitive, IrType.Variant, Ref(a))),
      Declare(pb, Call(ToPrimitive, IrType.Variant, Ref(b))),
      Declare(ta, TagOf(Ref(pa))),
      Declare(tb, TagOf(Ref(pb))),
      If(All2(Is(ta, IrVariantTag.BigInt), Is(tb, IrVariantTag.BigInt)),
        Declare(x, Payload(pa, IrVariantTag.BigInt)),
        Declare(y, Payload(pb, IrVariantTag.BigInt)),
        If(Code(0), Made(Binary(IrBinaryOp.And, Ref(x), Ref(y)))),
        If(Code(1), Made(Binary(IrBinaryOp.Or, Ref(x), Ref(y)))),
        If(Code(2), Made(Binary(IrBinaryOp.Xor, Ref(x), Ref(y)))),
        Declare(left, new IrConditional(Code(3), Ref(y), Binary(IrBinaryOp.Subtract, Big(0), Ref(y)))),
        If(Equal(Ref(x), Big(0)), Made(Big(0))),
        If(Binary(IrBinaryOp.GreaterOrEqual, Ref(left), Big(ShiftLimit)), RangeError(SizeMessage)),
        If(Binary(IrBinaryOp.Less, Ref(left), Big(-ShiftLimit)), Made(new IrConditional(Binary(IrBinaryOp.Less, Ref(x), Big(0)), Big(-1), Big(0)))),
        Declare(count, new IrConvert(IrType.I32, Ref(left), IrConversion.Wrap)),
        If(Binary(IrBinaryOp.GreaterOrEqual, Ref(count), I32(0)), Made(Binary(IrBinaryOp.ShiftLeft, Ref(x), Ref(count)))),
        Made(Binary(IrBinaryOp.ShiftRight, Ref(x), Binary(IrBinaryOp.Subtract, I32(0), Ref(count))))),
      If(Any(Is(ta, IrVariantTag.BigInt), Is(tb, IrVariantTag.BigInt)), TypeError(MixedMessage)),
      Return(Box(IrVariantTag.F64, Call(Bits, IrType.F64, Ref(code), Ref(pa), Ref(pb)))));
  }

  /// <summary><see cref="BigNegate"/>: the operand to a primitive; a BigInt negated, anything else as <see cref="Negate"/> makes it.</summary>
  private static IrFunction BuildBigNegate() {
    var (a, p, t) = (Local("a", IrType.Variant), Local("p", IrType.Variant), Local("t", IrType.I32));
    return Function(BigNegate, IrType.Variant, [a],
      Declare(p, Call(ToPrimitive, IrType.Variant, Ref(a))),
      Declare(t, TagOf(Ref(p))),
      If(Is(t, IrVariantTag.BigInt), Return(Box(IrVariantTag.BigInt, new IrUnary(IrUnaryOp.Negate, Payload(p, IrVariantTag.BigInt))))),
      Return(Box(IrVariantTag.F64, Call(Negate, IrType.F64, Ref(p)))));
  }

  /// <summary><see cref="BigBitNot"/>: the operand to a primitive; a BigInt's two's complement flipped, -x - 1n, anything else as <see cref="BitNot"/> makes it.</summary>
  private static IrFunction BuildBigBitNot() {
    var (a, p, t) = (Local("a", IrType.Variant), Local("p", IrType.Variant), Local("t", IrType.I32));
    return Function(BigBitNot, IrType.Variant, [a],
      Declare(p, Call(ToPrimitive, IrType.Variant, Ref(a))),
      Declare(t, TagOf(Ref(p))),
      If(Is(t, IrVariantTag.BigInt), Return(Box(IrVariantTag.BigInt, new IrUnary(IrUnaryOp.BitNot, Payload(p, IrVariantTag.BigInt))))),
      Return(Box(IrVariantTag.F64, Call(BitNot, IrType.F64, Ref(p)))));
  }

  /// <summary><see cref="BigText"/>: <c>0</c> for zero, else the digits of the magnitude from the last, after a minus sign for a negative value.</summary>
  private static IrFunction BuildBigText() {
    var (v, negative, text) = (Local("v", IrType.BigInt), Local("m", IrType.Bool), Local("s", IrType.String));
    var digit = new IrConvert(IrType.U16, Binary(IrBinaryOp.Add, new IrConvert(IrType.I32, Binary(IrBinaryOp.Remainder, Ref(v), Big(10)), IrConversion.Wrap), I32('0')), IrConversion.Wrap);
    return Function(BigText, IrType.String, [v],
      If(Equal(Ref(v), Big(0)), Return(new IrStrConst("0"))),
      Declare(negative, Binary(IrBinaryOp.Less, Ref(v), Big(0))),
      If(Ref(negative), Assign(v, Binary(IrBinaryOp.Subtract, Big(0), Ref(v)))),
      Declare(text, new IrStrConst("")),
      new IrWhile(Binary(IrBinaryOp.Greater, Ref(v), Big(0)), new IrBlock([
        Assign(text, Concat(Intrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, digit), Ref(text))),
        Assign(v, Binary(IrBinaryOp.Divide, Ref(v), Big(10)))
      ])),
      Return(new IrConditional(Ref(negative), Concat(new IrStrConst("-"), Ref(text)), Ref(text))));
  }

  /// <summary>
  /// <see cref="BigOfText"/>: the text without the white space and line terminators around it, <c>0n</c> where nothing is left; a
  /// decimal integer with an optional sign, or <c>0x</c>, <c>0o</c> or <c>0b</c> and the digits of that radix without one; anything
  /// else <c>undefined</c>, as <see cref="Lowering.BigIntOf"/> reads a literal.
  /// </summary>
  private static IrFunction BuildBigOfText() {
    var (s, start, end, radix, negative) = (Local("s", IrType.String), Local("i", IrType.I32), Local("e", IrType.I32), Local("r", IrType.I32), Local("m", IrType.Bool));
    var (value, digit, unit) = (Local("v", IrType.BigInt), Local("d", IrType.I32), Local("u", IrType.I32));
    IrExpr Unit(IrExpr at) => new IrConvert(IrType.I32, Intrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, Ref(s), at), IrConversion.Wrap);
    IrExpr Within(IrExpr of, int low, int high) => low == high ? Equal(of, I32(low))
      : All2(Binary(IrBinaryOp.GreaterOrEqual, of, I32(low)), Binary(IrBinaryOp.LessOrEqual, of, I32(high)));
    IrExpr Space(IrExpr at) => Any([.. Lowering.Spaces.Select(range => Within(Unit(at), range.Low, range.High))]);
    IrExpr Plus(IrLocal local, int by) => Binary(IrBinaryOp.Add, Ref(local), I32(by));
    IrExpr Lower(IrExpr of) => Binary(IrBinaryOp.Or, of, I32(32));
    var undefined = Return(new IrVariantOf(IrVariantTag.Undefined, null));
    return Function(BigOfText, IrType.Variant, [s],
      Declare(start, I32(0)),
      Declare(end, Intrinsic(IrIntrinsicOp.StrLength, IrType.I32, Ref(s))),
      new IrWhile(All2(Binary(IrBinaryOp.Less, Ref(start), Ref(end)), Space(Ref(start))), new IrBlock([Assign(start, Plus(start, 1))])),
      new IrWhile(All2(Binary(IrBinaryOp.Greater, Ref(end), Ref(start)), Space(Plus(end, -1))), new IrBlock([Assign(end, Plus(end, -1))])),
      If(Equal(Ref(start), Ref(end)), Return(Box(IrVariantTag.BigInt, Big(0)))),
      Declare(radix, I32(10)),
      Declare(negative, Bool(false)),
      Declare(unit, Unit(Ref(start))),
      new IrIf(All2(Binary(IrBinaryOp.Greater, Binary(IrBinaryOp.Subtract, Ref(end), Ref(start)), I32(2)), All2(Equal(Ref(unit), I32('0')),
          Any(Equal(Lower(Unit(Plus(start, 1))), I32('x')), Equal(Lower(Unit(Plus(start, 1))), I32('o')), Equal(Lower(Unit(Plus(start, 1))), I32('b'))))),
        new IrBlock([
          Assign(radix, new IrConditional(Equal(Lower(Unit(Plus(start, 1))), I32('x')), I32(16), new IrConditional(Equal(Lower(Unit(Plus(start, 1))), I32('o')), I32(8), I32(2)))),
          Assign(start, Plus(start, 2))
        ]),
        new IrBlock([
          If(Any(Equal(Ref(unit), I32('+')), Equal(Ref(unit), I32('-'))), Assign(negative, Equal(Ref(unit), I32('-'))), Assign(start, Plus(start, 1)))
        ])),
      If(Equal(Ref(start), Ref(end)), undefined),
      Declare(value, Big(0)),
      new IrWhile(Binary(IrBinaryOp.Less, Ref(start), Ref(end)), new IrBlock([
        Assign(unit, Unit(Ref(start))),
        // A digit of radix 36 at most, 36 for any other code unit.
        Declare(digit, new IrConditional(Within(Ref(unit), '0', '9'), Binary(IrBinaryOp.Subtract, Ref(unit), I32('0')),
          new IrConditional(Within(Lower(Ref(unit)), 'a', 'z'), Binary(IrBinaryOp.Subtract, Lower(Ref(unit)), I32('a' - 10)), I32(36)))),
        If(Binary(IrBinaryOp.GreaterOrEqual, Ref(digit), Ref(radix)), undefined),
        Assign(value, Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Multiply, Ref(value), new IrConvert(IrType.BigInt, Ref(radix), IrConversion.Wrap)), new IrConvert(IrType.BigInt, Ref(digit), IrConversion.Wrap))),
        Assign(start, Plus(start, 1))
      ])),
      Return(Box(IrVariantTag.BigInt, new IrConditional(Ref(negative), Binary(IrBinaryOp.Subtract, Big(0), Ref(value)), Ref(value)))));
  }

  /// <summary>
  /// <see cref="BigOrder"/>: a NaN is unordered, an infinity beyond every BigInt; otherwise the BigInt against the floor of the
  /// Number, which is a BigInt exactly, and where they are equal the Number's fraction makes it the greater.
  /// </summary>
  private static IrFunction BuildBigOrder() {
    var (x, y, floor, whole) = (Local("x", IrType.BigInt), Local("y", IrType.F64), Local("f", IrType.F64), Local("w", IrType.BigInt));
    return Function(BigOrder, IrType.I32, [x, y],
      If(Binary(IrBinaryOp.NotEqual, Ref(y), Ref(y)), Return(I32(2))),
      If(Equal(Ref(y), F64(double.PositiveInfinity)), Return(I32(-1))),
      If(Equal(Ref(y), F64(double.NegativeInfinity)), Return(I32(1))),
      Declare(floor, Intrinsic(IrIntrinsicOp.Floor, IrType.F64, Ref(y))),
      Declare(whole, new IrConvert(IrType.BigInt, Ref(floor), IrConversion.Trap)),
      If(Binary(IrBinaryOp.Less, Ref(x), Ref(whole)), Return(I32(-1))),
      If(Binary(IrBinaryOp.Greater, Ref(x), Ref(whole)), Return(I32(1))),
      Return(new IrConditional(Equal(Ref(floor), Ref(y)), I32(0), I32(-1))));
  }

  /// <summary><see cref="BigTextOrder"/>: the BigInt beside what <see cref="BigOfText"/> makes of the string, unordered where that is undefined.</summary>
  private static IrFunction BuildBigTextOrder() {
    var (x, s, read, y) = (Local("x", IrType.BigInt), Local("s", IrType.String), Local("r", IrType.Variant), Local("y", IrType.BigInt));
    return Function(BigTextOrder, IrType.I32, [x, s],
      Declare(read, Call(BigOfText, IrType.Variant, Ref(s))),
      If(Not(HoldsBig(read)), Return(I32(2))),
      Declare(y, Payload(read, IrVariantTag.BigInt)),
      Return(new IrConditional(Binary(IrBinaryOp.Less, Ref(x), Ref(y)), I32(-1), new IrConditional(Binary(IrBinaryOp.Greater, Ref(x), Ref(y)), I32(1), I32(0)))));
  }

  /// <summary>
  /// <see cref="BigCompare"/>: two BigInts by value; a BigInt and a string by the BigInt StringToBigInt makes of it, unordered where
  /// it makes none; a BigInt and any other primitive by <see cref="BigOrder"/> of its Number, the order turned where the BigInt is right.
  /// </summary>
  private static IrFunction BuildBigCompare() {
    var (a, b, ta, tb) = (Local("a", IrType.Variant), Local("b", IrType.Variant), Local("ta", IrType.I32), Local("tb", IrType.I32));
    var (left, right, order) = (Local("l", IrType.Variant), Local("r", IrType.Variant), Local("o", IrType.I32));
    IrExpr Order(IrExpr left, IrExpr right) => new IrConditional(Binary(IrBinaryOp.Less, left, right), I32(-1), new IrConditional(Binary(IrBinaryOp.Greater, left, right), I32(1), I32(0)));
    IrExpr Turned(IrExpr value) => new IrConditional(Equal(value, I32(2)), I32(2), Binary(IrBinaryOp.Subtract, I32(0), value));
    return Function(BigCompare, IrType.I32, [a, b],
      Declare(ta, TagOf(Ref(a))),
      Declare(tb, TagOf(Ref(b))),
      If(All2(Is(ta, IrVariantTag.BigInt), Is(tb, IrVariantTag.BigInt)), Return(Order(Payload(a, IrVariantTag.BigInt), Payload(b, IrVariantTag.BigInt)))),
      If(Is(ta, IrVariantTag.String),
        Declare(left, Call(BigOfText, IrType.Variant, Payload(a, IrVariantTag.String))),
        If(Not(HoldsBig(left)), Return(I32(2))),
        Return(Order(Payload(left, IrVariantTag.BigInt), Payload(b, IrVariantTag.BigInt)))),
      If(Is(tb, IrVariantTag.String),
        Declare(right, Call(BigOfText, IrType.Variant, Payload(b, IrVariantTag.String))),
        If(Not(HoldsBig(right)), Return(I32(2))),
        Return(Order(Payload(a, IrVariantTag.BigInt), Payload(right, IrVariantTag.BigInt)))),
      If(Is(ta, IrVariantTag.BigInt), Return(Call(BigOrder, IrType.I32, Payload(a, IrVariantTag.BigInt), Call(ToNumber, IrType.F64, Ref(b))))),
      Declare(order, Call(BigOrder, IrType.I32, Payload(b, IrVariantTag.BigInt), Call(ToNumber, IrType.F64, Ref(a)))),
      Return(Turned(Ref(order))));
  }

  /// <summary>Whether a variant holds a BigInt.</summary>
  private static IrExpr HoldsBig(IrLocal variant) => Equal(TagOf(Ref(variant)), I32((int)IrVariantTag.BigInt));

}
