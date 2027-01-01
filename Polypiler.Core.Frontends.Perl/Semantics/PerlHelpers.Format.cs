using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Semantics;

/// <summary>
/// The conversions of perl's <c>sprintf</c> (#1904), as perlfunc documents them and perl 5.42 writes
/// them: a number in a radix or as <c>%e %f %g</c>, a text, each with its flags, width and precision.
/// The lowering parses a constant format and calls one helper per directive. The digits of a float
/// are those of C's <c>printf</c>: the exact binary value rounded half to even, from the functions
/// Python's format specs share (<see cref="FloatTextFunctions"/>).
/// </summary>
public static partial class PerlHelpers {

  /// <summary><c>(variant, i32 conversion, i32 flags, i32 width, i32 precision) → str</c>: a number's directive, <c>d u o x X b B e E f F g G</c>; a negative width left-justifies, a negative precision is none.</summary>
  public const string FormatNumber = "PlyPlFmtNum";

  /// <summary><c>(str, i32 flags, i32 width, i32 precision) → str</c>: a text's directive, <c>%s</c>, <c>%c</c> and <c>%%</c>: cut to the precision, padded to the width.</summary>
  public const string FormatText = "PlyPlFmtStr";

  /// <summary>The flag <c>-</c>: justified to the left.</summary>
  public const int FlagMinus = 1;

  /// <summary>The flag <c>+</c>: a plus sign in front of a number that is not negative.</summary>
  public const int FlagPlus = 2;

  /// <summary>The flag space: a space in front of a number that is not negative.</summary>
  public const int FlagSpace = 4;

  /// <summary>The flag <c>0</c>: padded with zeros.</summary>
  public const int FlagZero = 8;

  /// <summary>The flag <c>#</c>: the prefix of a radix, the point of a float.</summary>
  public const int FlagAlternate = 16;

  private static readonly string DoubleText = FloatTextFunctions.DoubleText(Prefix);

  private static IEnumerable<IrFunction> BuildFormatting() => [BuildFormatNumber(), BuildFormatText(), .. FloatTextFunctions.Build(Prefix)];

  private static IrExpr Flag(IrLocal flags, int flag) => Ne(new IrBinary(IrBinaryOp.And, Use(flags), I32(flag)), I32(0));

  /// <summary>A negative width as the flag <c>-</c> and its magnitude, as perl takes one from <c>*</c>.</summary>
  private static IrStmt Justified(IrLocal flags, IrLocal width)
    => If(Lt(Use(width), I32(0)), Assign(flags, new IrBinary(IrBinaryOp.Or, Use(flags), I32(FlagMinus))), Assign(width, Neg(Use(width))));

  private static IrExpr Repeat(string text, IrExpr count) => Intrinsic(IrIntrinsicOp.StrRepeat, IrType.String, Text(text), count);

  private static IrExpr Cat(params IrExpr[] parts) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, parts);

  private static IrExpr StartsWith(IrExpr text, string start) => Intrinsic(IrIntrinsicOp.StrStartsWith, IrType.Bool, text, Text(start));

  /// <summary>
  /// A number's directive: an infinity or a NaN as <c>Inf</c>, <c>-Inf</c>, <c>NaN</c> for every
  /// conversion, a plus in front of a positive infinity for <c>+</c> and space alike; a float's digits
  /// at the precision, 6 without one; an integer's digits - <c>d</c> of the IV signed, a UV's bits
  /// too, the others of its bits unsigned - with at least as many digits as the precision and none
  /// for a zero at precision 0; the sign of <c>d</c> and of a float, the prefix of <c>#</c>
  /// (<c>0</c> for <c>o</c> unless the digits start with one, <c>0x 0X 0b 0B</c> for a number that is
  /// not zero); then the width, filled with zeros after the sign and the prefix for <c>0</c>, unless an
  /// integer has a precision.
  /// </summary>
  private static IrFunction BuildFormatNumber() {
    var (v, conversion, flags, width, precision) = (Local("v", IrType.Variant), Local("conversion", IrType.I32), Local("flags", IrType.I32), Local("width", IrType.I32),
      Local("precision", IrType.I32));
    var (number, t, x, sign, prefix, digits, zeros, magnitude, iv, fill) = (Local("number", IrType.Variant), Local("t", IrType.I32), Local("x", IrType.F64),
      Local("sign", IrType.String), Local("prefix", IrType.String), Local("digits", IrType.String), Local("zeros", IrType.Bool), Local("magnitude", IrType.U64),
      Local("iv", IrType.I64), Local("fill", IrType.I32));
    IrExpr IsConversion(params char[] codes) => Any([.. codes.Select(code => Eq(Use(conversion), I32(code)))]);
    IrExpr Radix(int radix, bool upper) => NumberTextOperations.Radix(Use(magnitude), radix, 1, upper, RadixMode.TwoComplement);
    IrExpr Signed() => new IrConditional(Flag(flags, FlagPlus), Text("+"), new IrConditional(Flag(flags, FlagSpace), Text(" "), Text("")));
    return Function(FormatNumber, IrType.String, [v, conversion, flags, width, precision],
      Justified(flags, width),
      Declare(number, Call(ToNumber, IrType.Variant, Use(v))),
      Declare(t, TagOf(Use(number))),
      If(Is(t, IrVariantTag.F64),
        Declare(x, Payload(number, IrVariantTag.F64)),
        If(Ne(Use(x), Use(x)), Return(Call(FormatText, IrType.String, Text("NaN"), Use(flags), Use(width), I32(-1)))),
        If(Intrinsic(IrIntrinsicOp.IsInfinity, IrType.Bool, Use(x)),
          Return(Call(FormatText, IrType.String, new IrConditional(Lt(Use(x), F64(0)), Text("-Inf"),
            new IrConditional(Any(Flag(flags, FlagPlus), Flag(flags, FlagSpace)), Text("+Inf"), Text("Inf"))), Use(flags), Use(width), I32(-1))))),
      Declare(sign, Text("")),
      Declare(prefix, Text("")),
      Declare(digits, Text("")),
      Declare(zeros, Lt(Use(precision), I32(0))),
      new IrIf(IsConversion('e', 'E', 'f', 'F', 'g', 'G'), new IrBlock([
        Assign(digits, Call(DoubleText, IrType.String, Call(NumberValue, IrType.F64, Use(number)), Use(conversion),
          new IrConditional(Lt(Use(precision), I32(0)), I32(6), Use(precision)), Flag(flags, FlagAlternate), Bool(false), Bool(false))),
        Assign(sign, Signed()),
        If(StartsWith(Use(digits), "-"), Assign(sign, Text("-")), Assign(digits, Substring(Use(digits), I32(1), Minus(Length(Use(digits)), I32(1))))),
        Assign(zeros, Bool(true))
      ]), new IrBlock([
        Declare(iv, Call(IntegerValue, IrType.I64, Use(number))),
        Declare(magnitude, Unsigned(Use(iv))),
        If(Eq(Use(conversion), I32('d')),
          Assign(magnitude, Magnitude(Use(iv))),
          Assign(sign, new IrConditional(Lt(Use(iv), I64(0)), Text("-"), Signed()))),
        Assign(digits, new IrConditional(Eq(Use(conversion), I32('o')), Radix(8, false),
          new IrConditional(Eq(Use(conversion), I32('x')), Radix(16, false), new IrConditional(Eq(Use(conversion), I32('X')), Radix(16, true),
            new IrConditional(IsConversion('b', 'B'), Radix(2, false), Intrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, Use(magnitude))))))),
        If(Ge(Use(precision), I32(0)),
          If(Both(Eq(Use(precision), I32(0)), Eq(Use(magnitude), U64(0))), Assign(digits, Text(""))),
          Assign(digits, Intrinsic(IrIntrinsicOp.StrPadStart, IrType.String, Use(digits), Use(precision), Text("0")))),
        If(Flag(flags, FlagAlternate),
          If(Both(Eq(Use(conversion), I32('o')), Not(StartsWith(Use(digits), "0"))), Assign(prefix, Text("0"))),
          If(Ne(Use(magnitude), U64(0)),
            If(Eq(Use(conversion), I32('x')), Assign(prefix, Text("0x"))),
            If(Eq(Use(conversion), I32('X')), Assign(prefix, Text("0X"))),
            If(Eq(Use(conversion), I32('b')), Assign(prefix, Text("0b"))),
            If(Eq(Use(conversion), I32('B')), Assign(prefix, Text("0B")))))
      ])),
      Declare(fill, Minus(Use(width), Length(Cat(Use(sign), Use(prefix), Use(digits))))),
      If(Le(Use(fill), I32(0)), Return(Cat(Use(sign), Use(prefix), Use(digits)))),
      If(Flag(flags, FlagMinus), Return(Cat(Use(sign), Use(prefix), Use(digits), Repeat(" ", Use(fill))))),
      If(Both(Flag(flags, FlagZero), Use(zeros)), Return(Cat(Use(sign), Use(prefix), Repeat("0", Use(fill)), Use(digits)))),
      Return(Cat(Repeat(" ", Use(fill)), Use(sign), Use(prefix), Use(digits))));
  }

  /// <summary>A text's directive: cut to the precision where it has one, then padded to the width, on the right for <c>-</c>, else on the left with zeros for <c>0</c> and spaces otherwise.</summary>
  private static IrFunction BuildFormatText() {
    var (s, flags, width, precision) = (Local("s", IrType.String), Local("flags", IrType.I32), Local("width", IrType.I32), Local("precision", IrType.I32));
    return Function(FormatText, IrType.String, [s, flags, width, precision],
      Justified(flags, width),
      If(Both(Ge(Use(precision), I32(0)), Lt(Use(precision), Length(Use(s)))), Assign(s, Substring(Use(s), I32(0), Use(precision)))),
      If(Flag(flags, FlagMinus), Return(Intrinsic(IrIntrinsicOp.StrPadEnd, IrType.String, Use(s), Use(width), Text(" ")))),
      Return(Intrinsic(IrIntrinsicOp.StrPadStart, IrType.String, Use(s), Use(width), new IrConditional(Flag(flags, FlagZero), Text("0"), Text(" ")))));
  }

}
