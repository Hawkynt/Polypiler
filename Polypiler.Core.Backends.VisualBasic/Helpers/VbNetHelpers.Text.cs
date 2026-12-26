namespace Polypiler.Core.Backends.VisualBasic.Net;

/// <summary>
/// The texts of ECMA-262 the framework makes otherwise: a split with a limit or an empty separator, a
/// padding by several characters, the first occurrence replaced (#3329), and a fixed number of digits,
/// where .NET takes a tie to the even digit (#3330).
/// </summary>
public static partial class VbNetHelpers {

  /// <summary><c>PlySplit(text, separator, limit)</c>: JavaScript's <c>split</c>, a negative limit for none.</summary>
  public const string Split = "PlySplit";

  /// <summary><c>PlyPad(text, length, filler, atStart)</c>: JavaScript's <c>padStart</c> and <c>padEnd</c>.</summary>
  public const string Pad = "PlyPad";

  /// <summary><c>PlyReplaceFirst(text, needle, replacement)</c>: the first occurrence replaced, the text itself without one.</summary>
  public const string ReplaceFirst = "PlyReplaceFirst";

  /// <summary><c>PlyFixed(x, digits)</c>: JavaScript's <c>toFixed</c>.</summary>
  public const string Fixed = "PlyFixed";

  /// <summary>The framework stops at one part more than the limit, which holds the rest and is cut off.</summary>
  private static VnMethod SplitDeclaration() => Function(Split, "String()", [new("text", "String"), new("separator", "String"), new("limit", "Integer")],
    new VnDim("count", "Integer", new VnTernary(B(N("limit"), "<", L("0")), N("Integer.MaxValue"), N("limit"))),
    When(B(Length("separator"), "=", L("0")),
      new VnDim("units", "String()", new VnNewArray("String", B(Call("System.Math.Min", N("count"), Length("text")), "-", L("1")), [])),
      new VnDim("i", "Integer", L("0")),
      While(B(N("i"), "<", Length("units")), new VnAssign(Call("units", N("i")), "=", Of(N("text"), "Substring", N("i"), L("1"))), Set("i", "+=", L("1"))),
      new VnReturn(N("units"))),
    When(B(N("count"), "<", N("Integer.MaxValue")), Set("count", "+=", L("1"))),
    new VnDim("parts", "String()", Of(N("text"), "Split", new VnNewArray("String", null, [N("separator")]), N("count"), N("System.StringSplitOptions.None"))),
    When(B(B(N("limit"), ">=", L("0")), "AndAlso", B(Length("parts"), ">", N("limit"))), new VnCallStatement(Call("System.Array.Resize", N("parts"), N("limit")))),
    new VnReturn(N("parts")));

  private static VnMethod PadDeclaration() => Function(Pad, "String", [new("text", "String"), new("length", "Integer"), new("filler", "String"), new("atStart", "Boolean")],
    When(B(B(N("length"), "<=", Length("text")), "OrElse", B(Length("filler"), "=", L("0"))), new VnReturn(N("text"))),
    new VnDim("builder", "System.Text.StringBuilder", new VnNew("System.Text.StringBuilder", [N("length")])),
    When(new VnUnary("Not", N("atStart")), new VnCallStatement(Of(N("builder"), "Append", N("text")))),
    new VnDim("missing", "Integer", B(N("length"), "-", Length("text"))),
    While(B(N("missing"), ">", Length("filler")), new VnCallStatement(Of(N("builder"), "Append", N("filler"))), Set("missing", "-=", Length("filler"))),
    new VnCallStatement(Of(N("builder"), "Append", N("filler"), L("0"), N("missing"))),
    When(N("atStart"), new VnCallStatement(Of(N("builder"), "Append", N("text")))),
    new VnReturn(Of(N("builder"), "ToString")));

  private static VnMethod ReplaceFirstDeclaration() => Function(ReplaceFirst, "String", [new("text", "String"), new("needle", "String"), new("replacement", "String")],
    new VnDim("at", "Integer", Of(N("text"), "IndexOf", N("needle"), N("System.StringComparison.Ordinal"))),
    When(B(N("at"), "<", L("0")), new VnReturn(N("text"))),
    new VnReturn(Call("System.String.Concat", Of(N("text"), "Substring", L("0"), N("at")), N("replacement"), Of(N("text"), "Substring", B(N("at"), "+", Length("needle"))))));

  /// <summary>
  /// The framework's digits are exact and take a tie to the even one. A number is a tie at n digits when
  /// 2^(n + 1) times it is odd: of x * 10^n = m + 1/2 the denominator of x is 2^(n + 1), as x is a
  /// dyadic fraction. One digit more shows the last digit before the 5: an odd one was rounded up, an
  /// even one is raised by one, which carries nowhere. The sum with 0 takes the sign off a zero.
  /// </summary>
  private static VnMethod FixedDeclaration() {
    VnExpression Digits(VnExpression count) => Of(N("x"), "ToString", B(new VnString("F"), "&", Of(count, "ToString", N(InvariantCulture))), N(InvariantCulture));
    return Function(Fixed, "String", [new("x", "Double"), new("digits", "Integer")],
      When(B(Call("Double.IsNaN", N("x")), "OrElse", B(Call("System.Math.Abs", N("x")), ">=", L("1.0E+21"))), new VnReturn(Call(FormatEcma, N("x")))),
      Set("x", "+=", L("0.0")),
      new VnDim("text", "String", Digits(N("digits"))),
      When(B(B(B(Call("System.Math.Abs", N("x")), "*", Call("System.Math.Pow", L("2.0"), B(N("digits"), "+", L("1")))), "Mod", L("2.0")), "=", L("1.0")),
        new VnDim("exact", "String", Digits(B(N("digits"), "+", L("1")))),
        new VnDim("last", "Integer", Call("System.Convert.ToInt32", At("exact", B(Length("exact"), "-", new VnTernary(B(N("digits"), "=", L("0")), L("3"), L("2")))))),
        When(B(B(N("last"), "Mod", L("2")), "=", L("0")),
          new VnReturn(B(Of(N("text"), "Substring", L("0"), B(Length("text"), "-", L("1"))), "&", Call("System.Convert.ToChar", B(N("last"), "+", L("1"))))))),
      new VnReturn(N("text")));
  }

}
