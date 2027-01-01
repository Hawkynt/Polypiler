using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Polypiler.Core.IR;

/// <summary>
/// The text of a <c>double</c> at a precision, as C's <c>printf</c> and CPython's
/// <c>PyOS_double_to_string</c> write it, built as IR functions a frontend binds into its module. The
/// digits are those of <c>_Py_dg_dtoa</c>: the exact binary value scaled by a power of ten and rounded
/// half to even, computed with integers, so a tie such as 0.125 at two places is a tie and goes to the
/// even digit. The layout is <c>Python/pystrtod.c</c>'s <c>format_float_short</c>. A frontend names
/// the functions with a prefix of its own; Python's format specs (#1750) and Perl's <c>sprintf</c>
/// (#1904) both build on them.
/// </summary>
public static class FloatTextFunctions {

  private static readonly IrType _i32 = IrType.I32;
  private static readonly IrType _str = IrType.String;
  private static readonly IrType _bool = IrType.Bool;
  private static readonly IrType _big = IrType.BigInt;
  private static readonly IrType _f64 = IrType.F64;

  /// <summary>
  /// The name of <c>(f64 x, i32 code, i32 precision, bool alternate, bool addDot0, bool noNegativeZero) → str</c>:
  /// <c>PyOS_double_to_string</c> of the codes <c>e E f F g G r</c>, the code a code unit. Without
  /// <c>addDot0</c> the codes <c>e f g</c> and their capitals are C's <c>%e %f %g</c>; a NaN is
  /// <c>nan</c> and an infinity <c>inf</c>, in capitals for a capital code.
  /// </summary>
  /// <param name="prefix">The prefix of the names of the functions.</param>
  public static string DoubleText(string prefix) => Named(prefix, "DoubleText");

  /// <summary>The name of <c>bigint → str</c>: the decimal digits of an integer, a minus sign in front of a negative one.</summary>
  /// <param name="prefix">The prefix of the names of the functions.</param>
  public static string IntText(string prefix) => Named(prefix, "IntText");

  /// <summary>The name of <c>(str, i32) → str</c>: a text repeated, none for a count below one.</summary>
  /// <param name="prefix">The prefix of the names of the functions.</param>
  public static string Repeated(string prefix) => Named(prefix, "Repeated");

  /// <summary>The functions under a prefix: the text of a double and the integer arithmetic it takes.</summary>
  /// <param name="prefix">The prefix of the names of the functions.</param>
  /// <returns>The functions, every one of which only calls the others.</returns>
  public static IReadOnlyList<IrFunction> Build(string prefix) {
    var names = new Names(DoubleText(prefix), IntText(prefix), Repeated(prefix), Named(prefix, "Pow10"), Named(prefix, "Scaled"), Named(prefix, "DecimalExponent"));
    return [BuildDoubleText(names), BuildIntText(names), BuildRepeated(names), BuildPow10(names), BuildScaled(names), BuildDecimalExponent(names)];
  }

  private static string Named(string prefix, string name) {
    ArgumentException.ThrowIfNullOrEmpty(prefix);
    return prefix + name;
  }

  private sealed record Names(string DoubleText, string IntText, string Repeated, string Pow10, string Scaled, string DecimalExponent);

  /// <summary>
  /// <c>PyOS_double_to_string</c> of the codes <c>e E f F g G r</c>. The digits are <c>_Py_dg_dtoa</c>'s:
  /// the shortest that read back for <c>r</c>, else the exact value rounded half to even to as many
  /// significant digits (<c>e</c>, <c>g</c>) or places (<c>f</c>), trailing zeros dropped.
  /// </summary>
  private static IrFunction BuildDoubleText(Names names) {
    var (x, code, precision, alternate, addDot0, noNegativeZero) = (Local("x", _f64), Local("code", _i32), Local("precision", _i32), Local("alternate", _bool),
      Local("addDot0", _bool), Local("noNegativeZero", _bool));
    var (upper, mode, negative, a, digits, decpt, s, at, mantissa, power, point, whole) = (Local("upper", _bool), Local("mode", _i32), Local("negative", _bool), Local("a", _f64),
      Local("digits", _str), Local("decpt", _i32), Local("s", _str), Local("at", _i32), Local("mantissa", _str), Local("power", _i32), Local("point", _i32), Local("whole", _str));
    var (bits, exponent, num, den, k, scaled) = (Local("bits", IrType.I64), Local("exponent", _i32), Local("num", _big), Local("den", _big), Local("k", _i32), Local("scaled", _big));
    var (size, useExp, exp, vstart, vend, r) = (Local("size", _i32), Local("useExp", _bool), Local("exp", _i32), Local("vstart", _i32), Local("vend", _i32), Local("r", _str));
    IrExpr GreaterThan(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Greater, left, right);
    IrExpr AtMost(IrExpr left, IrExpr right) => Binary(IrBinaryOp.LessOrEqual, left, right);
    IrExpr Zeros(IrExpr count) => Call(names.Repeated, _str, Text("0"), count);
    return Function(names.DoubleText, _str, [x, code, precision, alternate, addDot0, noNegativeZero],
      Declare(upper, Any(Equal(Ref(code), Unit('E')), Equal(Ref(code), Unit('F')), Equal(Ref(code), Unit('G')))),
      If(Ref(upper), Assign(code, Plus(Ref(code), Int32('a' - 'A')))),
      // _Py_dg_dtoa's modes: 0 the shortest, 2 significant digits, 3 places after the point.
      Declare(mode, Choose(Equal(Ref(code), Unit('r')), Int32(0), Choose(Equal(Ref(code), Unit('f')), Int32(3), Int32(2)))),
      If(Equal(Ref(code), Unit('e')), Increment(precision)),
      If(All2(Equal(Ref(code), Unit('g')), Equal(Ref(precision), Int32(0))), Assign(precision, Int32(1))),
      If(Intrinsic(IrIntrinsicOp.IsNaN, _bool, Ref(x)), Return(Choose(Ref(upper), Text("NAN"), Text("nan")))),
      Declare(negative, Intrinsic(IrIntrinsicOp.IsNegative, _bool, Ref(x))),
      If(Intrinsic(IrIntrinsicOp.IsInfinity, _bool, Ref(x)), Return(Cat(Choose(Ref(negative), Text("-"), Text("")), Choose(Ref(upper), Text("INF"), Text("inf"))))),
      Declare(a, Intrinsic(IrIntrinsicOp.Abs, _f64, Ref(x))),
      Declare(digits, Text("0")),
      Declare(decpt, Int32(1)),
      If(Unequal(Ref(a), Float(0)),
        IfElse(Equal(Ref(mode), Int32(0)), [
          // The shortest digits that read back, those of ECMA-262's Number::toString.
          Declare(s, Intrinsic(IrIntrinsicOp.FormatEcma, _str, Ref(a))),
          Declare(at, Intrinsic(IrIntrinsicOp.StrIndexOf, _i32, Ref(s), Text("e"))),
          Declare(mantissa, Ref(s)),
          Declare(power, Int32(0)),
          If(AtLeast(Ref(at), Int32(0)),
            Assign(mantissa, Substring(Ref(s), Int32(0), Ref(at))),
            Assign(power, new IrConvert(_i32, Intrinsic(IrIntrinsicOp.ParseNumberEcma, _f64, Substring(Ref(s), Plus(Ref(at), Int32(1)))), IrConversion.Trap))),
          Declare(point, Intrinsic(IrIntrinsicOp.StrIndexOf, _i32, Ref(mantissa), Text("."))),
          Declare(whole, Ref(mantissa)),
          Assign(digits, Ref(mantissa)),
          If(AtLeast(Ref(point), Int32(0)),
            Assign(whole, Substring(Ref(mantissa), Int32(0), Ref(point))),
            Assign(digits, Cat(Ref(whole), Substring(Ref(mantissa), Plus(Ref(point), Int32(1)))))),
          Assign(decpt, Plus(Length(Ref(whole)), Ref(power))),
          While(Intrinsic(IrIntrinsicOp.StrStartsWith, _bool, Ref(digits), Text("0")), Assign(digits, Substring(Ref(digits), Int32(1))), Assign(decpt, Minus(Ref(decpt), Int32(1))))
        ], [
          // The exact value num / den: the significand and the power of two of the bits.
          Declare(bits, Intrinsic(IrIntrinsicOp.FloatBits, IrType.I64, Ref(a))),
          Declare(exponent, Convert(_i32, Binary(IrBinaryOp.ShiftRightLogical, Ref(bits), Int32(52)))),
          Declare(num, Convert(_big, Binary(IrBinaryOp.And, Ref(bits), new IrConst(IrType.I64, (1L << 52) - 1)))),
          IfElse(Equal(Ref(exponent), Int32(0)), [Assign(exponent, Int32(1))], [Assign(num, Plus(Ref(num), Big(BigInteger.One << 52)))]),
          Assign(exponent, Minus(Ref(exponent), Int32(1075))),
          Declare(den, Big(1)),
          IfElse(AtLeast(Ref(exponent), Int32(0)), [Assign(num, Binary(IrBinaryOp.ShiftLeft, Ref(num), Ref(exponent)))], [
            Assign(den, Binary(IrBinaryOp.ShiftLeft, Ref(den), new IrUnary(IrUnaryOp.Negate, Ref(exponent))))
          ]),
          Declare(scaled, Big(0)),
          IfElse(Equal(Ref(mode), Int32(2)), [
            Declare(k, Call(names.DecimalExponent, _i32, Ref(num), Ref(den))),
            Assign(scaled, Call(names.Scaled, _big, Ref(num), Ref(den), Minus(Minus(Ref(precision), Int32(1)), Ref(k)))),
            If(Equal(Ref(scaled), Call(names.Pow10, _big, Ref(precision))), Assign(scaled, Call(names.Pow10, _big, Minus(Ref(precision), Int32(1)))), Increment(k)),
            Assign(digits, Call(names.IntText, _str, Ref(scaled))),
            Assign(decpt, Plus(Ref(k), Int32(1)))
          ], [
            Assign(scaled, Call(names.Scaled, _big, Ref(num), Ref(den), Ref(precision))),
            IfElse(Equal(Ref(scaled), Big(0)), [Assign(digits, Text("")), Assign(decpt, new IrUnary(IrUnaryOp.Negate, Ref(precision)))], [
              Assign(digits, Call(names.IntText, _str, Ref(scaled))),
              Assign(decpt, Minus(Length(Ref(digits)), Ref(precision)))
            ])
          ])
        ]),
        While(Intrinsic(IrIntrinsicOp.StrEndsWith, _bool, Ref(digits), Text("0")), Assign(digits, Substring(Ref(digits), Int32(0), Minus(Length(Ref(digits)), Int32(1)))))),
      If(All2(All2(Ref(noNegativeZero), Ref(negative)), Any(Equal(Length(Ref(digits)), Int32(0)), Intrinsic(IrIntrinsicOp.StrEquals, _bool, Ref(digits), Text("0")))),
        Assign(negative, Bool(false))),
      // format_float_short: the slice vdigits[vstart:vend] of the digits padded with zeros on both sides.
      Declare(size, Length(Ref(digits))),
      Declare(vend, Ref(size)),
      Declare(useExp, Bool(false)),
      If(Equal(Ref(code), Unit('e')), Assign(useExp, Bool(true)), Assign(vend, Ref(precision))),
      If(Equal(Ref(code), Unit('f')), Assign(vend, Plus(Ref(decpt), Ref(precision)))),
      If(Equal(Ref(code), Unit('g')),
        If(Any(AtMost(Ref(decpt), Int32(-4)), GreaterThan(Ref(decpt), Choose(Ref(addDot0), Minus(Ref(precision), Int32(1)), Ref(precision)))), Assign(useExp, Bool(true))),
        If(Ref(alternate), Assign(vend, Ref(precision)))),
      If(All2(Equal(Ref(code), Unit('r')), Any(AtMost(Ref(decpt), Int32(-4)), GreaterThan(Ref(decpt), Int32(16)))), Assign(useExp, Bool(true))),
      Declare(exp, Int32(0)),
      If(Ref(useExp), Assign(exp, Minus(Ref(decpt), Int32(1))), Assign(decpt, Int32(1))),
      Declare(vstart, Choose(AtMost(Ref(decpt), Int32(0)), Minus(Ref(decpt), Int32(1)), Int32(0))),
      IfElse(All2(Not(Ref(useExp)), Ref(addDot0)), [Assign(vend, Max(Ref(vend), Plus(Ref(decpt), Int32(1))))], [Assign(vend, Max(Ref(vend), Ref(decpt)))]),
      Declare(r, Choose(Ref(negative), Text("-"), Text(""))),
      IfElse(AtMost(Ref(decpt), Int32(0)), [Append(r, Cat(Zeros(Minus(Ref(decpt), Ref(vstart))), Text("."), Zeros(new IrUnary(IrUnaryOp.Negate, Ref(decpt)))))], [
        Append(r, Zeros(new IrUnary(IrUnaryOp.Negate, Ref(vstart))))
      ]),
      IfElse(All2(GreaterThan(Ref(decpt), Int32(0)), AtMost(Ref(decpt), Ref(size))), [
        Append(r, Cat(Substring(Ref(digits), Int32(0), Ref(decpt)), Text("."), Substring(Ref(digits), Ref(decpt))))
      ], [Append(r, Ref(digits))]),
      IfElse(Less(Ref(size), Ref(decpt)), [Append(r, Cat(Zeros(Minus(Ref(decpt), Ref(size))), Text("."), Zeros(Minus(Ref(vend), Ref(decpt)))))], [
        Append(r, Zeros(Minus(Ref(vend), Ref(size))))
      ]),
      If(All2(Intrinsic(IrIntrinsicOp.StrEndsWith, _bool, Ref(r), Text(".")), Not(Ref(alternate))), Assign(r, Substring(Ref(r), Int32(0), Minus(Length(Ref(r)), Int32(1))))),
      If(Ref(useExp),
        Append(r, Cat(Choose(Ref(upper), Text("E"), Text("e")), Choose(Less(Ref(exp), Int32(0)), Text("-"), Text("+")),
          Intrinsic(IrIntrinsicOp.StrPadStart, _str, Intrinsic(IrIntrinsicOp.FormatEcma, _str, Intrinsic(IrIntrinsicOp.Abs, _i32, Ref(exp))), Int32(2), Text("0"))))),
      Return(Ref(r)));
  }

  /// <summary>The decimal digits of an integer, eighteen at a time.</summary>
  private static IrFunction BuildIntText(Names names) {
    var n = Local("n", _big);
    var chunk = Big(BigInteger.Pow(10, 18));
    IrExpr Digits(IrExpr value) => Intrinsic(IrIntrinsicOp.FormatEcma, _str, new IrConvert(IrType.I64, value, IrConversion.Wrap));
    return Function(names.IntText, _str, [n],
      If(Less(Ref(n), Big(0)), Return(Cat(Text("-"), Call(names.IntText, _str, new IrUnary(IrUnaryOp.Negate, Ref(n)))))),
      If(Less(Ref(n), chunk), Return(Digits(Ref(n)))),
      Return(Cat(Call(names.IntText, _str, Binary(IrBinaryOp.Divide, Ref(n), chunk)),
        Intrinsic(IrIntrinsicOp.StrPadStart, _str, Digits(Binary(IrBinaryOp.Remainder, Ref(n), chunk)), Int32(18), Text("0")))));
  }

  /// <summary><c>(str, i32) → str</c>: a text repeated, none for a count below one.</summary>
  private static IrFunction BuildRepeated(Names names) {
    var (text, count) = (Local("text", _str), Local("count", _i32));
    return Function(names.Repeated, _str, [text, count],
      If(Binary(IrBinaryOp.LessOrEqual, Ref(count), Int32(0)), Return(Text(""))),
      Return(Intrinsic(IrIntrinsicOp.StrRepeat, _str, Ref(text), Ref(count))));
  }

  /// <summary><c>i32 → bigint</c>: ten to a power that is not negative.</summary>
  private static IrFunction BuildPow10(Names names) {
    var (count, r) = (Local("count", _i32), Local("r", _big));
    return Function(names.Pow10, _big, [count],
      Declare(r, Big(1)),
      While(Binary(IrBinaryOp.Greater, Ref(count), Int32(0)), Assign(r, Binary(IrBinaryOp.Multiply, Ref(r), Big(10))), Assign(count, Minus(Ref(count), Int32(1)))),
      Return(Ref(r)));
  }

  /// <summary><c>(bigint num, bigint den, i32 shift) → bigint</c>: num / den × 10^shift rounded half to even.</summary>
  private static IrFunction BuildScaled(Names names) {
    var (num, den, shift, q, r) = (Local("num", _big), Local("den", _big), Local("shift", _i32), Local("q", _big), Local("r", _big));
    return Function(names.Scaled, _big, [num, den, shift],
      IfElse(AtLeast(Ref(shift), Int32(0)), [Assign(num, Binary(IrBinaryOp.Multiply, Ref(num), Call(names.Pow10, _big, Ref(shift))))], [
        Assign(den, Binary(IrBinaryOp.Multiply, Ref(den), Call(names.Pow10, _big, new IrUnary(IrUnaryOp.Negate, Ref(shift)))))
      ]),
      Declare(q, Binary(IrBinaryOp.Divide, Ref(num), Ref(den))),
      Declare(r, Binary(IrBinaryOp.Multiply, Binary(IrBinaryOp.Remainder, Ref(num), Ref(den)), Big(2))),
      If(Any(Binary(IrBinaryOp.Greater, Ref(r), Ref(den)), All2(Equal(Ref(r), Ref(den)), Equal(Binary(IrBinaryOp.Remainder, Ref(q), Big(2)), Big(1)))),
        Assign(q, Plus(Ref(q), Big(1)))),
      Return(Ref(q)));
  }

  /// <summary><c>(bigint num, bigint den) → i32</c>: the k with 10^k ≤ num / den &lt; 10^(k+1), from the counts of their digits.</summary>
  private static IrFunction BuildDecimalExponent(Names names) {
    var (num, den, k) = (Local("num", _big), Local("den", _big), Local("k", _i32));
    return Function(names.DecimalExponent, _i32, [num, den],
      Declare(k, Minus(Length(Call(names.IntText, _str, Ref(num))), Length(Call(names.IntText, _str, Ref(den))))),
      IfElse(AtLeast(Ref(k), Int32(0)), [
        If(Less(Ref(num), Binary(IrBinaryOp.Multiply, Ref(den), Call(names.Pow10, _big, Ref(k)))), Return(Minus(Ref(k), Int32(1))))
      ], [
        If(Less(Binary(IrBinaryOp.Multiply, Ref(num), Call(names.Pow10, _big, new IrUnary(IrUnaryOp.Negate, Ref(k)))), Ref(den)), Return(Minus(Ref(k), Int32(1))))
      ]),
      Return(Ref(k)));
  }

  #region The nodes the functions are built of

  private static IrLocal Local(string name, IrType type) => new(name, type);

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrConst Int32(int value) => new(IrType.I32, value);

  private static IrExpr Unit(char value) => Int32(value);

  private static IrBigConst Big(BigInteger value) => new(value);

  private static IrConst Float(double value) => new(IrType.F64, IrOperators.Bits(IrType.F64, value));

  private static IrConst Bool(bool value) => new(IrType.Bool, value ? 1 : 0);

  private static IrExpr Text(string value) => new IrStrConst(value);

  private static IrExpr Call(string function, IrType type, params IrExpr[] arguments) => new IrCall(function, type, arguments);

  private static IrExpr Intrinsic(IrIntrinsicOp op, IrType type, params IReadOnlyList<IrExpr> arguments) => new IrIntrinsic(op, type, arguments);

  private static IrExpr Convert(IrType type, IrExpr operand) => new IrConvert(type, operand);

  private static IrExpr Cat(params IrExpr[] parts) => parts.Length == 1 ? parts[0] : new IrIntrinsic(IrIntrinsicOp.StrConcat, _str, parts);

  private static IrExpr Length(IrExpr text) => Intrinsic(IrIntrinsicOp.StrLength, _i32, text);

  private static IrExpr Substring(IrExpr text, IrExpr start) => Intrinsic(IrIntrinsicOp.StrSubstring, _str, text, start);

  private static IrExpr Substring(IrExpr text, IrExpr start, IrExpr length) => Intrinsic(IrIntrinsicOp.StrSubstring, _str, text, start, length);

  private static IrExpr Binary(IrBinaryOp op, IrExpr left, IrExpr right) => new IrBinary(op, left, right);

  private static IrExpr Equal(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Equal, left, right);

  private static IrExpr Unequal(IrExpr left, IrExpr right) => Binary(IrBinaryOp.NotEqual, left, right);

  private static IrExpr Less(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Less, left, right);

  private static IrExpr AtLeast(IrExpr left, IrExpr right) => Binary(IrBinaryOp.GreaterOrEqual, left, right);

  private static IrExpr Plus(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Add, left, right);

  private static IrExpr Minus(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Subtract, left, right);

  private static IrExpr Max(IrExpr left, IrExpr right) => Choose(Binary(IrBinaryOp.Greater, left, right), left, right);

  private static IrExpr Not(IrExpr operand) => new IrUnary(IrUnaryOp.LogicalNot, operand);

  private static IrExpr Any(params IrExpr[] terms) => terms.Aggregate((left, right) => Binary(IrBinaryOp.LogicalOr, left, right));

  private static IrExpr All2(IrExpr left, IrExpr right) => Binary(IrBinaryOp.LogicalAnd, left, right);

  private static IrExpr Choose(IrExpr condition, IrExpr whenTrue, IrExpr whenFalse) => new IrConditional(condition, whenTrue, whenFalse);

  private static IrStmt Declare(IrLocal local, IrExpr value) => new IrDeclare(local, value);

  private static IrStmt Assign(IrLocal local, IrExpr value) => new IrAssign(local, value);

  private static IrStmt Increment(IrLocal local) => Assign(local, Plus(Ref(local), Int32(1)));

  private static IrStmt Append(IrLocal text, IrExpr part) => Assign(text, Cat(Ref(text), part));

  private static IrStmt Return(IrExpr value) => new IrReturn(value);

  private static IrStmt If(IrExpr condition, params IReadOnlyList<IrStmt> then) => new IrIf(condition, new(then), null);

  private static IrStmt IfElse(IrExpr condition, IrStmt[] then, IrStmt[] otherwise) => new IrIf(condition, new IrBlock(then), new IrBlock(otherwise));

  private static IrStmt While(IrExpr condition, params IrStmt[] body) => new IrWhile(condition, new IrBlock(body));

  /// <summary>A function whose locals are those its body declares, in the order of their declarations.</summary>
  private static IrFunction Function(string name, IrType result, IrLocal[] parameters, params IrStmt[] body) {
    var locals = new List<IrLocal>();
    foreach (var statement in Statements(body))
      if (statement is IrDeclare declare && !locals.Contains(declare.Local))
        locals.Add(declare.Local);
    return new(name, false, result, parameters, locals, new IrBlock(body));
  }

  private static IEnumerable<IrStmt> Statements(IEnumerable<IrStmt> statements)
    => statements.SelectMany(statement => Statements(IrTree.Blocks(statement).SelectMany(block => block.Statements)).Prepend(statement));

  #endregion

}
