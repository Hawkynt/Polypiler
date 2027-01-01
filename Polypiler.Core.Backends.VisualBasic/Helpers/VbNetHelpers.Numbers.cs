using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

/// <summary>
/// The numbers of ECMA-262: the 32-bit words of a double (#3249), the texts of numbers (#3250) and
/// <c>parseInt</c> (#3251). The digits of a double are .NET's own shortest ones, laid out by
/// <c>Number::toString</c>; the radices <c>parseInt</c> leaves to the implementation follow V8's
/// approximation (BSD-3-Clause, THIRD-PARTY-NOTICE.V8.txt).
/// </summary>
public static partial class VbNetHelpers {

  /// <summary><c>PlyFormatEcma(x)</c>: a double as JavaScript writes it.</summary>
  public const string FormatEcma = "PlyFormatEcma";

  /// <summary><c>PlyRadix(x, radix, digits, upper)</c>: the digits of a <c>ULong</c>, padded with zeros.</summary>
  public const string Radix = "PlyRadix";

  /// <summary><c>PlyRadixSigned(x, radix, digits, upper)</c>: a <c>Long</c> as a minus sign and the digits of its magnitude.</summary>
  public const string RadixSigned = "PlyRadixSigned";

  /// <summary><c>PlyParseInt(text, radix)</c>: JavaScript's <c>parseInt</c>, a radix of 0 for none.</summary>
  public const string ParseInt = "PlyParseInt";

  /// <summary><c>PlyDigits(text, first, last, radix)</c>: the number of a run of digits, rounded to the nearest double.</summary>
  public const string Digits = "PlyDigits";

  /// <summary><c>PlyDigit(c)</c>: the value of a digit or an ASCII letter, 36 for any other character.</summary>
  public const string Digit = "PlyDigit";

  /// <summary><c>PlyIsSpace(c)</c>: whether a character is white space or a line terminator of ECMA-262.</summary>
  public const string Space = "PlyIsSpace";

  /// <summary>The part of a key that names the form of a helper for integer checks on.</summary>
  private const string WithChecks = "Checks";

  /// <summary>The key of <c>PlyToInt32(x)</c> or <c>PlyToUInt32(x)</c>: ECMA-262's <c>ToInt32</c> and <c>ToUint32</c>.</summary>
  /// <param name="type"><c>Integer</c> or <c>UInteger</c>.</param>
  /// <param name="checks">Whether the file is compiled with integer checks on, where a conversion function does not keep the low bits.</param>
  /// <returns>The key.</returns>
  public static string Word(string type, bool checks) => (type == "Integer" ? "PlyToInt32" : "PlyToUInt32") + (checks ? ":" + WithChecks : "");

  private const string InvariantCulture = "System.Globalization.CultureInfo.InvariantCulture";

  /// <summary>The first whole number whose digits <c>Double.ToString</c> may write with an exponent.</summary>
  private const string WholeLimit = "1000000000000000.0";

  /// <summary>V8's bound of the multiplier of one run of digits, the largest <c>UInteger</c> by 36.</summary>
  private const string LargestMultiplier = "119304647L";

  private static VnLiteral C(char c) => new($"\"{c}\"c");

  private static VnIf When(VnExpression condition, params VnStatement[] then) => new(condition, then, null);

  private static VnDo While(VnExpression condition, params VnStatement[] body) => new(condition, false, body);

  private static VnAssign Set(string name, string op, VnExpression value) => new(N(name), op, value);

  private static VnInvoke Of(VnExpression target, string method, params VnExpression[] arguments) => new(new VnMember(target, method), arguments);

  private static VnMember Length(string text) => new(N(text), "Length");

  private static VnInvoke At(string text, VnExpression index) => Of(N(text), "Chars", index);

  /// <summary>The low 32 bits of a number below 2^63 are those of the <c>Long</c> it truncates to; from there on it is whole, and its remainder by 2^32 is exact.</summary>
  private static VnMethod WordDeclaration(string name, bool checks) {
    var type = name == "PlyToInt32" ? "Integer" : "UInteger";
    VnExpression Low(VnExpression whole) => checks ? Call(Wrap(type), Call(Bits, Call("CLng", whole))) : Call(Conversion(type), Call("CLng", whole));
    return Function(name, type, [new("x", "Double")],
      When(B(Call("System.Math.Abs", N("x")), "<", L("9223372036854775808.0")), new VnReturn(Low(Call("System.Math.Truncate", N("x"))))),
      new VnDim("r", "Double", B(N("x"), "Mod", L("4294967296.0"))),
      When(Call("Double.IsNaN", N("r")), new VnReturn(L(type == "Integer" ? "0" : "0UI"))),
      new VnReturn(Low(N("r"))));
  }

  /// <summary>
  /// The framework writes an exponent only where it is larger than the number of digits or below -4,
  /// so the digits before it are padded, never split.
  /// </summary>
  private static VnMethod FormatEcmaDeclaration() {
    var mantissa = Of(N("text"), "Substring", L("0"), N("e"));
    return Function(FormatEcma, "String", [new("x", "Double")],
      When(B(B(Call("System.Math.Abs", N("x")), "<", L(WholeLimit)), "AndAlso", B(Call("System.Math.Truncate", N("x")), "=", N("x"))),
        new VnReturn(Of(Call("CLng", N("x")), "ToString", N(InvariantCulture)))),
      new VnDim("text", "String", Of(N("x"), "ToString", N(InvariantCulture))),
      new VnDim("e", "Integer", Of(N("text"), "IndexOf", C('E'))),
      When(B(N("e"), "<", L("0")), new VnReturn(N("text"))),
      new VnDim("exponent", "Integer", Call("Integer.Parse", Of(N("text"), "Substring", B(N("e"), "+", L("1"))), N(InvariantCulture))),
      When(B(B(N("exponent"), "<", L("-6")), "OrElse", B(N("exponent"), ">", L("20"))),
        new VnReturn(B(B(mantissa, "&", new VnTernary(B(N("exponent"), "<", L("0")), new VnString("e"), new VnString("e+"))), "&", Of(N("exponent"), "ToString", N(InvariantCulture))))),
      new VnDim("sign", "String", new VnTernary(B(N("x"), "<", L("0.0")), new VnString("-"), new VnString(""))),
      new VnDim("digits", "String", Of(Of(mantissa, "Replace", new VnString("-"), new VnString("")), "Replace", new VnString("."), new VnString(""))),
      When(B(N("exponent"), "<", L("0")),
        new VnReturn(B(B(B(N("sign"), "&", new VnString("0.")), "&", new VnNew("System.String", [C('0'), B(new VnUnary("-", N("exponent")), "-", L("1"))])), "&", N("digits")))),
      new VnReturn(B(N("sign"), "&", Of(N("digits"), "PadRight", B(N("exponent"), "+", L("1")), C('0')))));
  }

  /// <summary>The digits from the last to the first in a buffer of the largest padding, which is more than the 64 digits of a <c>ULong</c> in radix 2.</summary>
  private static VnMethod RadixDeclaration() {
    var most = NumberTextOperations.MaxPadding.ToString(CultureInfo.InvariantCulture);
    var last = (NumberTextOperations.MaxPadding - 1).ToString(CultureInfo.InvariantCulture);
    const string Letters = "0123456789abcdefghijklmnopqrstuvwxyz";
    return Function(Radix, "String", [new("x", "ULong"), new("radix", "Integer"), new("digits", "Integer"), new("upper", "Boolean")],
      new VnDim("table", "String", new VnTernary(N("upper"), new VnString(Letters.ToUpperInvariant()), new VnString(Letters))),
      new VnDim("buffer", "Char()", new VnNewArray("Char", L(last), [])),
      new VnDim("at", "Integer", L(most)),
      new VnDo(B(B(N("x"), "<>", L("0UL")), "OrElse", B(B(L(most), "-", N("at")), "<", N("digits"))), true, [
        Set("at", "-=", L("1")),
        new VnAssign(Call("buffer", N("at")), "=", At("table", Call("CInt", B(N("x"), "Mod", Call("CULng", N("radix")))))),
        Set("x", "\\=", Call("CULng", N("radix")))
      ]),
      new VnReturn(new VnNew("System.String", [N("buffer"), N("at"), B(L(most), "-", N("at"))])));
  }

  /// <summary>The magnitude of the smallest <c>Long</c> is no <c>Long</c>: one is added before the negation and after it.</summary>
  private static VnMethod RadixSignedDeclaration() {
    VnInvoke Written(VnExpression magnitude) => Call(Radix, magnitude, N("radix"), N("digits"), N("upper"));
    return Function(RadixSigned, "String", [new("x", "Long"), new("radix", "Integer"), new("digits", "Integer"), new("upper", "Boolean")],
      When(B(N("x"), "<", L("0L")), new VnReturn(B(new VnString("-"), "&", Written(B(Call("CULng", new VnUnary("-", B(N("x"), "+", L("1L")))), "+", L("1UL")))))),
      new VnReturn(Written(Call("CULng", N("x")))));
  }

  private static VnMethod ParseIntDeclaration() {
    var here = At("text", N("at"));
    var within = B(N("at"), "<", Length("text"));
    return Function(ParseInt, "Double", [new("text", "String"), new("radix", "Integer")],
      new VnDim("at", "Integer", L("0")),
      While(B(within, "AndAlso", Call(Space, here)), Set("at", "+=", L("1"))),
      new VnDim("negative", "Boolean", B(within, "AndAlso", B(here, "=", C('-')))),
      When(B(N("negative"), "OrElse", B(within, "AndAlso", B(here, "=", C('+')))), Set("at", "+=", L("1"))),
      When(B(B(B(B(N("radix"), "=", L("0")), "OrElse", B(N("radix"), "=", L("16"))), "AndAlso", B(B(N("at"), "+", L("1")), "<", Length("text"))),
          "AndAlso", B(B(here, "=", C('0')), "AndAlso", B(Call(Digit, At("text", B(N("at"), "+", L("1")))), "=", Call(Digit, C('x'))))),
        Set("radix", "=", L("16")), Set("at", "+=", L("2"))),
      When(B(N("radix"), "=", L("0")), Set("radix", "=", L("10"))),
      new VnDim("first", "Integer", N("at")),
      While(B(within, "AndAlso", B(Call(Digit, here), "<", N("radix"))), Set("at", "+=", L("1"))),
      When(B(B(N("at"), "=", N("first")), "OrElse", B(B(N("radix"), "<", L("2")), "OrElse", B(N("radix"), ">", L("36")))), new VnReturn(L("Double.NaN"))),
      new VnDim("value", "Double", Call(Digits, N("text"), N("first"), N("at"), N("radix"))),
      new VnReturn(new VnTernary(N("negative"), new VnUnary("-", N("value")), N("value"))));
  }

  /// <summary>
  /// Radix 10 is the framework's; a power of two keeps at least the first 59 bits and a sticky one,
  /// so the conversion to <c>Double</c> rounds once; any other radix adds V8's runs of digits, which
  /// start at the first digit that is not zero.
  /// </summary>
  private static VnMethod DigitsDeclaration() {
    var here = Call(Digit, At("text", N("first")));
    var more = B(N("first"), "<", N("last"));
    return Function(Digits, "Double", [new("text", "String"), new("first", "Integer"), new("last", "Integer"), new("radix", "Integer")],
      When(B(N("radix"), "=", L("10")),
        new VnReturn(Call("Double.Parse", Of(N("text"), "Substring", N("first"), B(N("last"), "-", N("first"))), N("System.Globalization.NumberStyles.None"), N(InvariantCulture)))),
      new VnDim("value", "Double", L("0.0")),
      When(B(B(N("radix"), "And", B(N("radix"), "-", L("1"))), "=", L("0")),
        new VnDim("bits", "ULong", L("0UL")),
        new VnDim("scale", "Double", L("1.0")),
        While(more,
          new VnIf(B(N("bits"), "<", L("&H800000000000000UL")), [Set("bits", "=", B(B(N("bits"), "*", Call("CULng", N("radix"))), "+", Call("CULng", here)))], [
            Set("scale", "*=", Call("CDbl", N("radix"))),
            When(B(here, "<>", L("0")), Set("bits", "=", B(N("bits"), "Or", L("1UL"))))
          ]),
          Set("first", "+=", L("1"))),
        new VnReturn(B(Call("CDbl", N("bits")), "*", N("scale")))),
      While(B(more, "AndAlso", B(here, "=", L("0"))), Set("first", "+=", L("1"))),
      While(more,
        new VnDim("part", "Long", L("0L")),
        new VnDim("multiplier", "Long", L("1L")),
        While(B(more, "AndAlso", B(B(N("multiplier"), "*", Call("CLng", N("radix"))), "<=", L(LargestMultiplier))),
          Set("part", "=", B(B(N("part"), "*", Call("CLng", N("radix"))), "+", Call("CLng", here))),
          Set("multiplier", "*=", Call("CLng", N("radix"))),
          Set("first", "+=", L("1"))),
        Set("value", "=", B(B(N("value"), "*", Call("CDbl", N("multiplier"))), "+", Call("CDbl", N("part"))))),
      new VnReturn(N("value")));
  }

  private static VnMethod DigitDeclaration()
    => Function(Digit, "Integer", [new("c", "Char")],
      new VnDim("code", "Integer", Call("System.Convert.ToInt32", N("c"))),
      When(B(B(N("code"), ">=", L("48")), "AndAlso", B(N("code"), "<=", L("57"))), new VnReturn(B(N("code"), "-", L("48")))),
      Set("code", "=", B(N("code"), "Or", L("32"))),
      new VnReturn(new VnTernary(B(B(N("code"), ">=", L("97")), "AndAlso", B(N("code"), "<=", L("122"))), B(N("code"), "-", L("87")), L("36"))));

  /// <summary>The characters of <c>WhiteSpace</c> and <c>LineTerminator</c> (ECMA-262 §12.2, §12.3): the ranges, then the single ones.</summary>
  private static VnMethod SpaceDeclaration() {
    VnBinary Between(string low, string high) => B(B(N("code"), ">=", L(low)), "AndAlso", B(N("code"), "<=", L(high)));
    var single = new[] { "32", "&HA0", "&H1680", "&H2028", "&H2029", "&H202F", "&H205F", "&H3000", "&HFEFF" };
    return Function(Space, "Boolean", [new("c", "Char")],
      new VnDim("code", "Integer", Call("System.Convert.ToInt32", N("c"))),
      new VnReturn(single.Aggregate(B(Between("9", "13"), "OrElse", Between("&H2000", "&H200A")), (test, code) => B(test, "OrElse", B(N("code"), "=", L(code))))));
  }

}
