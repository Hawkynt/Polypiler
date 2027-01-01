using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The lowering table of the text issue (#2933, #3073): the length and the code units of a string as UTF-16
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
    Assert.That(text, Does.Contain("return plyToInt32(x)").And.Contain("\treturn plyToInt32Far(x)\n").And.Contain("func plyToInt32Far(x float64) int32 {").And.Contain("math.Mod(x, 4294967296)"));
    Assert.That(Body(IrType.U32, [_x], new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [R(_x)])), Does.Contain("return uint32(plyToInt32(x))"));
  }

  /// <summary>What the go compiler inlines a call for (#3958): the helper of the numbers outside the range is one of its own, and comes with the other alone.</summary>
  [TestCase(IrIntrinsicOp.ToInt32)]
  [TestCase(IrIntrinsicOp.ToUint32)]
  public void WordOfADouble_LeavesTheNumbersOutsideTheRangeToAnotherHelper(IrIntrinsicOp op) {
    var type = op == IrIntrinsicOp.ToInt32 ? IrType.I32 : IrType.U32;
    var text = Emit(Returning(type, [_x], new IrIntrinsic(op, type, [R(_x)])));
    var helper = text[text.IndexOf("func plyToInt32(", StringComparison.Ordinal)..];
    Assert.That(helper[..helper.IndexOf("\n}\n", StringComparison.Ordinal)], Does.Not.Contain("math."));
    Assert.That(Emit(Returning(IrType.F64, [_x], R(_x))), Does.Not.Contain("plyToInt32"));
  }

  [Test]
  public void Substring_IsCutAtTheBytesItsCodeUnitsEndAt() {
    var from = Emit(Returning(IrType.String, [_s, _i], new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [R(_s), R(_i)])));
    Assert.That(from, Does.Contain("return plySubstringFrom(s, i)").And.Contain("func plyUTF16Offset(s string, n int32) int {").And.Not.Contain("func plySubstring("));
    var part = Emit(Returning(IrType.String, [_s, _i], new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [R(_s), R(_i), I(2)])));
    Assert.That(part, Does.Contain("return plySubstring(s, i, 2)").And.Contain("func plyUTF16Offset(").And.Contain("panic(\"half of a surrogate pair\")"));
  }

  [Test]
  public void Repeat_TestsOnlyACountThatMayBeNegative() {
    IrIntrinsic Repeated(IrExpr text, IrExpr count) => new(IrIntrinsicOp.StrRepeat, IrType.String, [text, count]);
    Assert.That(Emit(Returning(IrType.String, [_s], Repeated(R(_s), I(0)))), Does.Contain("return strings.Repeat(s, 0)").And.Contain("import \"strings\"").And.Not.Contain("plyRepeat"));
    Assert.That(Body(IrType.String, [_s], Repeated(R(_s), I(-1))), Does.Contain("return plyRepeat(s, -1)"));
    Assert.That(Emit(Returning(IrType.String, [_s, _i], Repeated(R(_s), R(_i)))), Does.Contain("return plyRepeat(s, i)").And.Contain("panic(\"integer overflow\")"));
    Assert.That(Body(IrType.String, [_i], Repeated(C(IrType.U16, '*'), R(_i))), Does.Contain("return plyRepeat(\"*\", i)"));
  }

  [Test]
  public void CodeUnitAsAString_IsTestedForHalfAPairUnlessItCannotBeOne() {
    var unit = L("u", IrType.U16);
    var narrow = L("b", IrType.U8);
    IrIntrinsic Text(IrExpr value) => new(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [value]);
    Assert.That(Emit(Returning(IrType.String, [unit], Text(R(unit)))), Does.Contain("return plyUnitText(u)").And.Contain("return string(rune(u))"));
    Assert.That(Body(IrType.String, [narrow], Text(new IrConvert(IrType.U16, R(narrow)))), Does.Contain("return string(rune(b))"));
    Assert.That(Body(IrType.String, [_i], Text(new IrConvert(IrType.U16, R(_i)))), Does.Contain("return plyUnitText(uint16(i))"));
    Assert.That(Body(IrType.String, [], Text(C(IrType.U16, 0xE9))), Does.Contain("return \"\u00E9\""));
    Assert.That(Problems(Returning(IrType.String, [], Text(C(IrType.U16, 0xD800)))), Has.One.Contains("PLY2151").And.One.Contains("lone surrogate"));
  }

  [Test]
  public void Order_IsThatOfCodeUnits_NotGosOwn() {
    var other = L("t", IrType.String);
    var text = Emit(Returning(IrType.Bool, [_s, other], Bin(IrBinaryOp.Less, new IrIntrinsic(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, [R(_s), R(other)]), I(0))));
    Assert.That(text, Does.Contain("return plyCompareText(s, t) < 0").And.Contain("func plyCompareText(a, b string) int32 {"));
  }

  [TestCase(IrTypeKind.U8, 2, RadixMode.TwoComplement, "return strconv.FormatUint(uint64(v), 2)")]
  [TestCase(IrTypeKind.I8, 16, RadixMode.TwoComplement, "return strconv.FormatUint(uint64(uint8(v)), 16)")]
  [TestCase(IrTypeKind.I32, 16, RadixMode.TwoComplement, "return strconv.FormatUint(uint64(uint32(v)), 16)")]
  [TestCase(IrTypeKind.I64, 8, RadixMode.TwoComplement, "return strconv.FormatUint(uint64(v), 8)")]
  [TestCase(IrTypeKind.I32, 36, RadixMode.SignMagnitude, "return strconv.FormatInt(int64(v), 36)")]
  [TestCase(IrTypeKind.I64, 7, RadixMode.SignMagnitude, "return strconv.FormatInt(v, 7)")]
  [TestCase(IrTypeKind.U64, 16, RadixMode.SignMagnitude, "return strconv.FormatUint(v, 16)")]
  public void DigitsOfARadix_AreThoseOfStrconv_WithoutBoxes(IrTypeKind kind, int radix, RadixMode mode, string expected) {
    var value = L("v", new[] { IrType.I8, IrType.U8, IrType.I32, IrType.I64, IrType.U64 }.Single(type => type.Kind == kind));
    var text = Emit(Returning(IrType.String, [value], NumberTextOperations.Radix(R(value), radix, 1, false, mode)));
    Assert.That(text, Does.Contain(expected).And.Contain("import \"strconv\"").And.Not.Contain("fmt").And.Not.Contain("plyPadZeros"));
  }

  [Test]
  public void DigitsOfARadix_ArePaddedBehindTheSign_AndInUpperCase() {
    var padded = Emit(Returning(IrType.String, [_i], NumberTextOperations.Radix(R(_i), 10, 5, false, RadixMode.SignMagnitude)));
    Assert.That(padded, Does.Contain("return plyPadZeros(strconv.FormatInt(int64(i), 10), 5)").And.Contain("func plyPadZeros(s string, n int) string {"));
    Assert.That(Body(IrType.String, [_i], NumberTextOperations.Radix(R(_i), 16, 0, true, RadixMode.TwoComplement)), Does.Contain("return strings.ToUpper(strconv.FormatUint(uint64(uint32(i)), 16))"));
    Assert.That(Body(IrType.String, [_i], NumberTextOperations.Radix(R(_i), 16, 8, true, RadixMode.TwoComplement)), Does.Contain("return plyPadZeros(strings.ToUpper(strconv.FormatUint(uint64(uint32(i)), 16)), 8)"));
    Assert.That(Body(IrType.String, [_i], NumberTextOperations.Radix(R(_i), 10, 5, true, RadixMode.SignMagnitude)), Does.Not.Contain("ToUpper"), "decimal digits have no case");
  }

  [Test]
  public void FixedDigits_RoundTiesAsTheirLanguageDoes() {
    var ecma = Emit(Returning(IrType.String, [_x], NumberTextOperations.Fixed(IrIntrinsicOp.FixedEcma, R(_x), 2)));
    Assert.That(ecma, Does.Contain("return plyFixedEcma(x, 2)").And.Contain("func plyFormatEcma(x float64) string {").And.Contain("math.Ldexp(x, digits+1)"));
    var net = Emit(Returning(IrType.String, [_x], NumberTextOperations.Fixed(IrIntrinsicOp.FixedDotNet, R(_x), 15)));
    Assert.That(net, Does.Contain("return plyFixedDotNet(x, 15)").And.Contain("func plyFixedDotNet(x float64, digits int) string {").And.Not.Contain("Ldexp"));
  }

  // #4560: 15 digits of a Double, 7 of a Single, whose exact value a float64 holds, and the separator as a text.
  [Test]
  public void TextOfVisualBasic_IsLaidOutByAHelper() {
    var single = L("y", IrType.F32);
    Assert.That(Emit(Returning(IrType.String, [_x], NumberTextOperations.VisualBasic(R(_x), '.'))), Does.Contain("return plyFormatVisualBasic(x, 15, \".\")").And.Contain("func plyFormatVisualBasic(x float64, precision int, point string) string {"));
    Assert.That(Emit(Returning(IrType.String, [single], NumberTextOperations.VisualBasic(R(single), ','))), Does.Contain("return plyFormatVisualBasic(float64(y), 7, \",\")"));
    Assert.That(Emit(Returning(IrType.String, [_x], new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [R(_x)]))), Does.Not.Contain("plyFormatVisualBasic"));
  }

}
