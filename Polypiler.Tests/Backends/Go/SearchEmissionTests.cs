using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The lowering table of the searches, parts, trims, paddings and code points of strings (#3053): Go's own
/// package where it answers the same question, a helper where a position or half of a surrogate pair counts.
/// What the helpers compute is run by the Go layer (<c>be-go-search.feature</c>).
/// </summary>
[TestFixture]
public sealed class SearchEmissionTests {

  private static readonly IrLocal _s = L("s", IrType.String), _t = L("t", IrType.String), _i = L("i", IrType.I32), _n = L("n", IrType.I32), _u = L("u", IrType.U16);

  private static readonly IrLocal _units = L("a", IrType.Array(IrType.U16)), _parts = L("p", IrType.Array(IrType.String));

  private static readonly IrConst _dotNet = StringOperations.Set(WhitespaceSet.DotNet), _ecma = StringOperations.Set(WhitespaceSet.Ecma);

  private static IrIntrinsic Op(IrIntrinsicOp op, params IrExpr[] arguments) => new(op, StringOperations.Signatures(op)[0].Result, arguments);

  private static string Of(IrExpr value, params IrLocal[] parameters) => Emit(Returning(value.Type, parameters, value));

  [TestCase(IrIntrinsicOp.StrContains, "strings.Contains(s, t)")]
  [TestCase(IrIntrinsicOp.StrStartsWith, "strings.HasPrefix(s, t)")]
  [TestCase(IrIntrinsicOp.StrEndsWith, "strings.HasSuffix(s, t)")]
  [TestCase(IrIntrinsicOp.StrIndexOf, "plyIndexText(s, t)")]
  [TestCase(IrIntrinsicOp.StrLastIndexOf, "plyLastIndexText(s, t)")]
  public void Search_IsGosOwnUnlessItGivesAPosition(IrIntrinsicOp op, string expected) {
    Assert.That(Of(Op(op, R(_s), R(_t)), _s, _t), Does.Contain("return " + expected).And.Contain("import \"strings\""));
    Assert.That(Of(Op(op, R(_s), C(IrType.U16, 'x')), _s), Does.Contain("return " + expected.Replace("t)", "\"x\")")));
    Assert.That(Of(Op(op, R(_s), R(_u)), _s, _u), Does.Contain("return " + expected.Replace("t)", "plyUnitText(u))")));
  }

  [TestCase(IrIntrinsicOp.StrIndexOf, "plyIndexTextFrom")]
  [TestCase(IrIntrinsicOp.StrLastIndexOf, "plyLastIndexTextFrom")]
  public void SearchFromAPosition_TestsIt(IrIntrinsicOp op, string helper)
    => Assert.That(Of(Op(op, R(_s), R(_t), R(_i)), _s, _t, _i), Does.Contain($"return {helper}(s, t, i)").And.Contain("panic(\"index out of range\")").And.Contain("func plyUTF16Len("));

  [TestCase(IrBinaryOp.GreaterOrEqual, 0, "return strings.Contains(s, t)")]
  [TestCase(IrBinaryOp.Greater, -1, "return strings.Contains(s, t)")]
  [TestCase(IrBinaryOp.NotEqual, -1, "return strings.Contains(s, t)")]
  [TestCase(IrBinaryOp.Less, 0, "return !strings.Contains(s, t)")]
  [TestCase(IrBinaryOp.LessOrEqual, -1, "return !strings.Contains(s, t)")]
  [TestCase(IrBinaryOp.Equal, -1, "return !strings.Contains(s, t)")]
  [TestCase(IrBinaryOp.Equal, 0, "return plyIndexText(s, t) == 0")]
  [TestCase(IrBinaryOp.NotEqual, 0, "return plyIndexText(s, t) != 0")]
  [TestCase(IrBinaryOp.Greater, 0, "return plyIndexText(s, t) > 0")]
  [TestCase(IrBinaryOp.GreaterOrEqual, -1, "return plyIndexText(s, t) >= -1")]
  [TestCase(IrBinaryOp.Less, 1, "return plyIndexText(s, t) < 1")]
  [TestCase(IrBinaryOp.LessOrEqual, 0, "return plyIndexText(s, t) <= 0")]
  public void PositionComparedWithAConstant_AsksGoWhetherThereIsOne(IrBinaryOp op, int bound, string expected)
    => Assert.That(Body(IrType.Bool, [_s, _t], Bin(op, Op(IrIntrinsicOp.StrIndexOf, R(_s), R(_t)), I(bound))), Does.Contain(expected));

  [TestCase(IrBinaryOp.LessOrEqual, 0, "return strings.Contains(s, t)")]
  [TestCase(IrBinaryOp.Less, -1, "return strings.Contains(s, t)")]
  [TestCase(IrBinaryOp.Greater, 0, "return !strings.Contains(s, t)")]
  [TestCase(IrBinaryOp.GreaterOrEqual, -1, "return !strings.Contains(s, t)")]
  [TestCase(IrBinaryOp.Equal, -1, "return !strings.Contains(s, t)")]
  public void ConstantComparedWithAPosition_IsTheComparisonTurnedAround(IrBinaryOp op, int bound, string expected)
    => Assert.That(Body(IrType.Bool, [_s, _t], Bin(op, I(bound), Op(IrIntrinsicOp.StrIndexOf, R(_s), R(_t)))), Does.Contain(expected));

  [Test]
  public void PositionFromAStart_IsAQuestionToGoOnlyFromZero() {
    IrBinary Found(IrExpr start) => Bin(IrBinaryOp.GreaterOrEqual, Op(IrIntrinsicOp.StrIndexOf, R(_s), R(_t), start), I(0));
    Assert.That(Of(Found(I(0)), _s, _t), Does.Contain("return strings.Contains(s, t)"));
    Assert.That(Of(Found(I(1)), _s, _t), Does.Contain("return plyIndexTextFrom(s, t, 1) >= 0"));
    Assert.That(Of(Found(R(_i)), _s, _t, _i), Does.Contain("return plyIndexTextFrom(s, t, i) >= 0"));
  }

  [Test]
  public void ReplaceAll_TestsOnlyANeedleThatMayBeEmpty() {
    Assert.That(Of(Op(IrIntrinsicOp.StrReplaceAll, R(_s), new IrStrConst("ab"), R(_t)), _s, _t), Does.Contain("return strings.ReplaceAll(s, \"ab\", t)").And.Not.Contain("plyReplaceText"));
    Assert.That(Of(Op(IrIntrinsicOp.StrReplaceAll, R(_s), R(_u), C(IrType.U16, '-')), _s, _u), Does.Contain("return strings.ReplaceAll(s, plyUnitText(u), \"-\")"));
    Assert.That(Of(Op(IrIntrinsicOp.StrReplaceAll, R(_s), new IrStrConst(""), R(_t)), _s, _t), Does.Contain("return plyReplaceText(s, \"\", t)"));
    Assert.That(Of(Op(IrIntrinsicOp.StrReplaceAll, R(_s), R(_t), new IrStrConst("")), _s, _t), Does.Contain("return plyReplaceText(s, t, \"\")").And.Contain("panic(\"invalid operation\")"));
  }

  [Test]
  public void ReplaceFirst_IsGosReplaceOnce()
    => Assert.That(Of(Op(IrIntrinsicOp.StrReplaceFirst, R(_s), R(_t), new IrStrConst("-")), _s, _t), Does.Contain("return strings.Replace(s, t, \"-\", 1)"));

  [Test]
  public void Split_IsGosOwnWithoutALimitAtASeparatorThatIsNotEmpty() {
    Assert.That(Of(Op(IrIntrinsicOp.StrSplit, R(_s), C(IrType.U16, ','), I(-1)), _s), Does.Contain("return strings.Split(s, \",\")").And.Not.Contain("plySplitText"));
    Assert.That(Of(Op(IrIntrinsicOp.StrSplit, R(_s), new IrStrConst("--"), I(-7)), _s), Does.Contain("return strings.Split(s, \"--\")"));
    Assert.That(Of(Op(IrIntrinsicOp.StrSplit, R(_s), new IrStrConst("--"), I(0)), _s), Does.Contain("return plySplitText(s, \"--\", 0)"));
    Assert.That(Of(Op(IrIntrinsicOp.StrSplit, R(_s), new IrStrConst("--"), R(_n)), _s, _n), Does.Contain("return plySplitText(s, \"--\", n)"));
    Assert.That(Of(Op(IrIntrinsicOp.StrSplit, R(_s), new IrStrConst(""), I(-1)), _s), Does.Contain("return plySplitText(s, \"\", -1)").And.Contain("panic(\"half of a surrogate pair\")"));
    Assert.That(Of(Op(IrIntrinsicOp.StrSplit, R(_s), R(_t), I(-1)), _s, _t), Does.Contain("return plySplitText(s, t, -1)"));
  }

  [Test]
  public void Join_TakesTheSeparatorBehindTheArray()
    => Assert.That(Of(Op(IrIntrinsicOp.StrJoin, new IrStrConst(","), R(_parts)), _parts), Does.Contain("return strings.Join(p, \",\")"));

  [Test]
  public void Join_OfASeparatorAndAnArrayThatCall_EvaluatesTheSeparatorFirst() {
    var made = new IrReturn(R(_s));
    var module = new IrModule("M", [
      Function("separator", IrType.String, [_s], made),
      Function("parts", IrType.Array(IrType.String), [_s], new IrReturn(Op(IrIntrinsicOp.StrSplit, R(_s), new IrStrConst(","), I(-1)))),
      Function("f", IrType.String, [_s], new IrReturn(Op(IrIntrinsicOp.StrJoin, new IrCall("separator", IrType.String, [R(_s)]), new IrCall("parts", IrType.Array(IrType.String), [R(_s)]))))
    ]);
    Assert.That(Emit(module), Does.Match(@"(\w+) := Separator\(s\)\n\treturn strings\.Join\(Parts\(s\), \1\)"));
  }

  [Test]
  public void ArrayThatMayBeNull_IsCheckedBeforeItIsJoinedOrMadeAString() {
    foreach (var (array, value) in new[] { (_parts, Op(IrIntrinsicOp.StrJoin, new IrStrConst(","), R(_parts))), (_units, Op(IrIntrinsicOp.StrFromCodeUnits, R(_units))) }) {
      var text = Emit(new IrModule("M", [Function("f", IrType.String, [array, _i], new IrIf(Bin(IrBinaryOp.Equal, R(_i), I(0)), Block(new IrAssign(array, new IrNull(array.Type))), null), new IrReturn(value))]));
      Assert.That(text, Does.Match(@"\(plyNotNil\w+\((p|a)\)").And.Contain("panic(\"null reference\")"));
    }
  }

  [Test]
  public void Trim_IsThatOfTheSet() {
    Assert.That(Of(Op(IrIntrinsicOp.StrTrim, R(_s), _dotNet), _s), Does.Contain("return strings.TrimSpace(s)"));
    Assert.That(Of(Op(IrIntrinsicOp.StrTrimStart, R(_s), _dotNet), _s), Does.Contain("return strings.TrimLeftFunc(s, unicode.IsSpace)").And.Contain("\t\"unicode\"\n"));
    Assert.That(Of(Op(IrIntrinsicOp.StrTrimEnd, R(_s), _dotNet), _s), Does.Contain("return strings.TrimRightFunc(s, unicode.IsSpace)"));
    Assert.That(Of(Op(IrIntrinsicOp.StrTrim, R(_s), _ecma), _s), Does.Contain("return strings.TrimFunc(s, plyEcmaSpace)").And.Contain("func plyEcmaSpace(r rune) bool {"));
    Assert.That(Of(Op(IrIntrinsicOp.StrTrimStart, R(_s), _ecma), _s), Does.Contain("return strings.TrimLeftFunc(s, plyEcmaSpace)"));
    Assert.That(Of(Op(IrIntrinsicOp.StrTrimEnd, R(_s), _ecma), _s), Does.Contain("return strings.TrimRightFunc(s, plyEcmaSpace)"));
  }

  [TestCase(IrIntrinsicOp.StrPadStart, "plyPadStart")]
  [TestCase(IrIntrinsicOp.StrPadEnd, "plyPadEnd")]
  public void Pad_CountsTheWidthInCodeUnits(IrIntrinsicOp op, string helper)
    => Assert.That(Of(Op(op, R(_s), R(_n), R(_t)), _s, _n, _t), Does.Contain($"return {helper}(s, n, t)").And.Contain("func plyPadding(").And.Contain("func plyUTF16Len(").And.Contain("func plyUTF16Offset("));

  [Test]
  public void CodePoint_IsReadThroughAHelperThatPanicsOutside() {
    Assert.That(Of(Op(IrIntrinsicOp.StrCodePointAt, R(_s), R(_i)), _s, _i), Does.Contain("return plyCodePointAt(s, i)").And.Contain("panic(\"index out of range\")"));
    Assert.That(Of(Op(IrIntrinsicOp.StrNextCodePoint, R(_s), R(_i)), _s, _i), Does.Contain("return plyCodePointUnits(s, i)").And.Contain("func plyCodePointAt("));
  }

  [Test]
  public void CodeUnits_AreThoseOfUtf16_AndHalfAPairMakesNoString() {
    Assert.That(Of(Op(IrIntrinsicOp.StrToCodeUnits, R(_s)), _s), Does.Contain("return utf16.Encode([]rune(s))").And.Contain("import \"unicode/utf16\""));
    Assert.That(Of(Op(IrIntrinsicOp.StrFromCodeUnits, R(_units)), _units), Does.Contain("return plyTextOfUnits(a)").And.Contain("panic(\"half of a surrogate pair\")").And.Contain("import \"unicode/utf8\""));
    Assert.That(Of(Op(IrIntrinsicOp.StrFromCodeUnits, R(_units), R(_i), R(_n)), _units, _i, _n), Does.Contain("return plyTextOfUnitRange(a, i, n)").And.Contain("func plyTextOfUnits(").And.Contain("panic(\"index out of range\")"));
  }

}
