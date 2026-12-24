using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The lowering table of the text issue (#2933): the length and the code units of a string as UTF-16
/// counts them, a test for the empty string without a count, the text and the parse of ECMA-262 and its
/// conversion of a double to 32 bits. What the helpers compute is run by the Go layer
/// (<c>be-go-text.feature</c>).
/// </summary>
[TestFixture]
public sealed class TextEmissionTests {

  private static readonly IrLocal _s = L("s", IrType.String), _i = L("i", IrType.I32), _x = L("x", IrType.F64);

  private static readonly IrIntrinsic _length = new(IrIntrinsicOp.StrLength, IrType.I32, [R(_s)]);

  [Test]
  public void Length_CountsTheCodeUnitsOfUtf16_NotTheBytes() {
    var text = Emit(Returning(IrType.I32, [_s], _length));
    Assert.That(text, Does.Contain("return plyUTF16Len(s)").And.Contain("func plyUTF16Len(s string) int32 {"));
    Assert.That(text, Does.Not.Contain("len(s)"));
  }

  [TestCase(IrBinaryOp.Equal, 0, "return s == \"\"")]
  [TestCase(IrBinaryOp.LessOrEqual, 0, "return s == \"\"")]
  [TestCase(IrBinaryOp.Less, 1, "return s == \"\"")]
  [TestCase(IrBinaryOp.NotEqual, 0, "return s != \"\"")]
  [TestCase(IrBinaryOp.Greater, 0, "return s != \"\"")]
  [TestCase(IrBinaryOp.GreaterOrEqual, 1, "return s != \"\"")]
  [TestCase(IrBinaryOp.Equal, 1, "return plyUTF16Len(s) == 1")]
  [TestCase(IrBinaryOp.Less, 0, "return plyUTF16Len(s) < 0")]
  [TestCase(IrBinaryOp.Greater, 1, "return plyUTF16Len(s) > 1")]
  public void LengthComparedWithAConstant_TellsTheEmptyStringWithoutACount(IrBinaryOp op, int bound, string expected)
    => Assert.That(Body(IrType.Bool, [_s], Bin(op, _length, I(bound))), Does.Contain(expected));

  [TestCase(IrBinaryOp.Equal, 0, "return s == \"\"")]
  [TestCase(IrBinaryOp.Less, 0, "return s != \"\"")]
  [TestCase(IrBinaryOp.LessOrEqual, 1, "return s != \"\"")]
  [TestCase(IrBinaryOp.Greater, 1, "return s == \"\"")]
  [TestCase(IrBinaryOp.GreaterOrEqual, 0, "return s == \"\"")]
  [TestCase(IrBinaryOp.LessOrEqual, 0, "return 0 <= plyUTF16Len(s)")]
  public void ConstantComparedWithALength_IsTheComparisonTurnedAround(IrBinaryOp op, int bound, string expected)
    => Assert.That(Body(IrType.Bool, [_s], Bin(op, I(bound), _length)), Does.Contain(expected));

  [Test]
  public void CodeUnit_IsReadThroughAHelperThatPanicsOutside() {
    var text = Emit(Returning(IrType.U16, [_s, _i], new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [R(_s), R(_i)])));
    Assert.That(text, Does.Contain("return plyCodeUnitAt(s, i)").And.Contain("panic(\"index out of range\")"));
  }

  [Test]
  public void TextOfADouble_IsTheShortestDigitsOfStrconvInTheLayoutOfEcma() {
    var text = Emit(Returning(IrType.String, [_x], new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [R(_x)])));
    Assert.That(text, Does.Contain("return plyFormatEcma(x)").And.Contain("strconv.FormatFloat(x, 102, -1, 64)").And.Contain("\t\"strconv\"\n"));
  }

  [Test]
  public void ParseInt_TakesTheRadixZeroWhereTheSourceNamesNone() {
    Assert.That(Body(IrType.F64, [_s], new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [R(_s)])), Does.Contain("return plyParseIntEcma(s, 0)"));
    var text = Emit(Returning(IrType.F64, [_s, _i], new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [R(_s), R(_i)])));
    Assert.That(text, Does.Contain("return plyParseIntEcma(s, i)").And.Contain("func plyEcmaDigit(c byte) int32 {").And.Contain("\t\"strings\"\n"));
    Assert.That(text, Does.Contain("\\ufeff"), "a byte order mark inside a Go file is an error, so it stays an escape");
  }

  [Test]
  public void WordOfADouble_NeverConvertsOneGoLeavesOpen() {
    var text = Emit(Returning(IrType.I32, [_x], new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [R(_x)])));
    Assert.That(text, Does.Contain("return plyToInt32(x)").And.Contain("math.Mod(x, 4294967296)"));
    Assert.That(Body(IrType.U32, [_x], new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [R(_x)])), Does.Contain("return uint32(plyToInt32(x))"));
  }

  [Test]
  public void Substring_IsStillRefused()
    => Assert.That(Problems(Returning(IrType.String, [_s], new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [R(_s), I(1)]))), Has.One.Contains("PLY2151").And.One.Contains("StrSubstring of str"));

}
