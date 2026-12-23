using System;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Checking;
using Polypiler.Core.Analysis.KnownBits;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.IR;
using static Polypiler.Tests.Analysis.AnalysisIr;
using Bits = Polypiler.Core.Analysis.KnownBits.KnownBits;

namespace Polypiler.Tests.Analysis;

/// <summary>The known-bits analysis (#89): facts of expressions, edges, decided comparisons and soundness under execution.</summary>
[TestFixture]
public sealed class KnownBitsAnalysisTests {

  private static readonly IrLocal _i = new("i", IrType.I32);
  private static readonly IrLocal _b = new("b", IrType.U8);
  private static readonly IrLocal _l = new("l", IrType.U64);

  private static IrExpr I(int value) => new IrConst(IrType.I32, value);

  private static Bits Of(int width, long zeros, long ones) => new(width, zeros, ones);

  /// <summary>The fact of an expression over <c>x, y: u32</c>, <c>i: i32</c>, <c>b: u8</c>, <c>l: u64</c> and <c>c: bool</c> at the entry of the body.</summary>
  private static Bits FactOf(IrExpr expression) {
    var function = Function([X, Y, _i, _b, _l, C], new IrReturn(K(0)));
    return new KnownBitsAnalysis(function).At(expression, ProgramPoint.Entry(function.Body));
  }

  private static IrExpr Mask(uint mask) => Op(IrBinaryOp.And, R(X), K(mask));

  private static IrExpr Call(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new IrIntrinsic(op, type, arguments);

  [TestCase("x << 4", 32, 0x0000000FL, 0L)]
  [TestCase("x | 0x80", 32, 0L, 0x80L)]
  [TestCase("x & 0xFF00", 32, 0xFFFF00FFL, 0L)]
  [TestCase("x >>> 28", 32, 0xFFFFFFF0L, 0L)]
  [TestCase("(x & 0x0F) | 0x30", 32, 0xFFFFFFC0L, 0x30L)]
  [TestCase("(x & 0x0F) + 0x10", 32, 0xFFFFFFE0L, 0x10L)]
  [TestCase("(x << 2) + (y << 2)", 32, 0x3L, 0L)]
  [TestCase("x * 12", 32, 0x3L, 0L)]
  [TestCase("(u32) (u8) x", 32, 0xFFFFFF00L, 0L)]
  [TestCase("x ^ x", 32, 0L, 0L)]
  [TestCase("(x | 1) ^ 1", 32, 0x1L, 0L)]
  [TestCase("~(x & 0x0F)", 32, 0L, 0xFFFFFFF0L)]
  [TestCase("-(x << 1)", 32, 0x1L, 0L)]
  [TestCase("(x << 4) - 1", 32, 0L, 0xFL)]
  [TestCase("(x << 4) - y", 32, 0L, 0L)]
  [TestCase("(x << 1) +checked 1", 32, 0L, 0x1L)]
  [TestCase("(x << 1) *checked 2", 32, 0x3L, 0L)]
  [TestCase("x << y", 32, 0L, 0L)]
  [TestCase("(x << 3) << y", 32, 0x7L, 0L)]
  [TestCase("(x >>> 3) >>> y", 32, 0xE0000000L, 0L)]
  [TestCase("x << 33", 32, 0x1L, 0L)]
  [TestCase("i >> 4", 32, 0L, 0L)]
  [TestCase("(i | 0x80000000) >> 4", 32, 0L, 0xF8000000L)]
  [TestCase("(i & 0x7FFFFFFF) >> 4", 32, 0xF8000000L, 0L)]
  [TestCase("(i | 0x80000000) >> y", 32, 0L, 0x80000000L)]
  [TestCase("(i & 0x7FFFFFFF) >> y", 32, 0x80000000L, 0L)]
  [TestCase("i >> y", 32, 0L, 0L)]
  [TestCase("x >> 4 unsigned", 32, 0xF0000000L, 0L)]
  [TestCase("(i64) (i | 0x80000000)", 64, 0L, -0x80000000L)]
  [TestCase("(u64) x", 64, -0x100000000L, 0L)]
  [TestCase("(i32) x", 32, 0L, 0L)]
  [TestCase("(u8) (x | 0xF0)", 8, 0L, 0xF0L)]
  [TestCase("(u32) c", 32, 0xFFFFFFFEL, 0L)]
  [TestCase("(u32) 2.5", 32, 0L, 0L)]
  [TestCase("x / 3", 32, 0L, 0L)]
  [TestCase("7 / 2", 32, 0xFFFFFFFCL, 0x3L)]
  [TestCase("7 % 0", 32, 0L, 0L)]
  [TestCase("rotl(x & 0xF, 4)", 32, 0xFFFFFF0FL, 0L)]
  [TestCase("rotr(x & 0xF, 4)", 32, 0x0FFFFFFFL, 0L)]
  [TestCase("rotl(x & 0xF, -4)", 32, 0x0FFFFFFFL, 0L)]
  [TestCase("rotl(x & 0xF, y)", 32, 0L, 0L)]
  [TestCase("bitreverse(x & 0xF)", 32, 0x0FFFFFFFL, 0L)]
  [TestCase("byteswap(x & 0xFF)", 32, 0x00FFFFFFL, 0L)]
  [TestCase("popcount(x)", 32, 0xFFFFFFC0L, 0L)]
  [TestCase("popcount(0xFF)", 32, 0xFFFFFFF7L, 0x8L)]
  [TestCase("lzcount(b)", 32, 0xFFFFFFF0L, 0L)]
  [TestCase("tzcount(l)", 32, 0xFFFFFF80L, 0L)]
  [TestCase("parity(x)", 32, 0xFFFFFFFEL, 0L)]
  [TestCase("max(x, y)", 32, 0L, 0L)]
  [TestCase("c ? x | 1 : x | 3", 32, 0L, 0x1L)]
  [TestCase("x == x | 1 ? 4 : 5", 32, 0xFFFFFFFAL, 0x4L)]
  [TestCase("1 < 2 ? 4 : 5", 32, 0xFFFFFFFBL, 0x4L)]
  [TestCase("1 > 2 ? 4 : 5", 32, 0xFFFFFFFAL, 0x5L)]
  [TestCase("(x & 12) == 5", 1, 0x1L, 0L)]
  [TestCase("(x | 1) != 0", 1, 0L, 0x1L)]
  [TestCase("c", 1, 0L, 0L)]
  [TestCase("x == y", 1, 0L, 0L)]
  [TestCase("-checked (i << 2)", 32, 0x3L, 0L)]
  [TestCase("(u8) x + (u8) y", 8, 0L, 0L)]
  [TestCase("string", 0, 0L, 0L)]
  public void Expressions_HaveTheirKnownBits(string expression, int width, long zeros, long ones) {
    IrExpr Unsigned(IrExpr operand, IrType type) => new IrConvert(type, operand);
    var parsed = expression switch {
      "x << 4" => Op(IrBinaryOp.ShiftLeft, R(X), I(4)),
      "x | 0x80" => Op(IrBinaryOp.Or, R(X), K(0x80)),
      "x & 0xFF00" => Mask(0xFF00),
      "x >>> 28" => Op(IrBinaryOp.ShiftRightLogical, R(X), I(28)),
      "(x & 0x0F) | 0x30" => Op(IrBinaryOp.Or, Mask(0x0F), K(0x30)),
      "(x & 0x0F) + 0x10" => Op(IrBinaryOp.Add, Mask(0x0F), K(0x10)),
      "(x << 2) + (y << 2)" => Op(IrBinaryOp.Add, Op(IrBinaryOp.ShiftLeft, R(X), I(2)), Op(IrBinaryOp.ShiftLeft, R(Y), I(2))),
      "x * 12" => Op(IrBinaryOp.Multiply, R(X), K(12)),
      "(u32) (u8) x" => Unsigned(Unsigned(R(X), IrType.U8), IrType.U32),
      "x ^ x" => Op(IrBinaryOp.Xor, R(X), R(X)),
      "(x | 1) ^ 1" => Op(IrBinaryOp.Xor, Op(IrBinaryOp.Or, R(X), K(1)), K(1)),
      "~(x & 0x0F)" => new IrUnary(IrUnaryOp.BitNot, Mask(0x0F)),
      "-(x << 1)" => new IrUnary(IrUnaryOp.Negate, Op(IrBinaryOp.ShiftLeft, R(X), I(1))),
      "(x << 4) - 1" => Op(IrBinaryOp.Subtract, Op(IrBinaryOp.ShiftLeft, R(X), I(4)), K(1)),
      "(x << 4) - y" => Op(IrBinaryOp.Subtract, Op(IrBinaryOp.ShiftLeft, R(X), I(4)), R(Y)),
      "(x << 1) +checked 1" => Op(IrBinaryOp.AddChecked, Op(IrBinaryOp.ShiftLeft, R(X), I(1)), K(1)),
      "(x << 1) *checked 2" => Op(IrBinaryOp.MultiplyChecked, Op(IrBinaryOp.ShiftLeft, R(X), I(1)), K(2)),
      "x << y" => Op(IrBinaryOp.ShiftLeft, R(X), new IrConvert(IrType.I32, R(Y))),
      "(x << 3) << y" => Op(IrBinaryOp.ShiftLeft, Op(IrBinaryOp.ShiftLeft, R(X), I(3)), new IrConvert(IrType.I32, R(Y))),
      "(x >>> 3) >>> y" => Op(IrBinaryOp.ShiftRightLogical, Op(IrBinaryOp.ShiftRightLogical, R(X), I(3)), new IrConvert(IrType.I32, R(Y))),
      "x << 33" => Op(IrBinaryOp.ShiftLeft, R(X), I(33)),
      "i >> 4" => Op(IrBinaryOp.ShiftRight, R(_i), I(4)),
      "(i | 0x80000000) >> 4" => Op(IrBinaryOp.ShiftRight, Op(IrBinaryOp.Or, R(_i), I(int.MinValue)), I(4)),
      "(i & 0x7FFFFFFF) >> 4" => Op(IrBinaryOp.ShiftRight, Op(IrBinaryOp.And, R(_i), I(int.MaxValue)), I(4)),
      "(i | 0x80000000) >> y" => Op(IrBinaryOp.ShiftRight, Op(IrBinaryOp.Or, R(_i), I(int.MinValue)), new IrConvert(IrType.I32, R(Y))),
      "(i & 0x7FFFFFFF) >> y" => Op(IrBinaryOp.ShiftRight, Op(IrBinaryOp.And, R(_i), I(int.MaxValue)), new IrConvert(IrType.I32, R(Y))),
      "i >> y" => Op(IrBinaryOp.ShiftRight, R(_i), new IrConvert(IrType.I32, R(Y))),
      "x >> 4 unsigned" => Op(IrBinaryOp.ShiftRight, R(X), I(4)),
      "(i64) (i | 0x80000000)" => new IrConvert(IrType.I64, Op(IrBinaryOp.Or, R(_i), I(int.MinValue))),
      "(u64) x" => new IrConvert(IrType.U64, R(X)),
      "(i32) x" => new IrConvert(IrType.I32, R(X)),
      "(u8) (x | 0xF0)" => new IrConvert(IrType.U8, Op(IrBinaryOp.Or, R(X), K(0xF0))),
      "(u32) c" => new IrConvert(IrType.U32, R(C)),
      "(u32) 2.5" => new IrConvert(IrType.U32, new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(2.5)), IrConversion.Saturate),
      "x / 3" => Op(IrBinaryOp.Divide, R(X), K(3)),
      "7 / 2" => Op(IrBinaryOp.Divide, K(7), K(2)),
      "7 % 0" => Op(IrBinaryOp.Remainder, K(7), K(0)),
      "rotl(x & 0xF, 4)" => Call(IrIntrinsicOp.RotateLeft, IrType.U32, Mask(0xF), I(4)),
      "rotr(x & 0xF, 4)" => Call(IrIntrinsicOp.RotateRight, IrType.U32, Mask(0xF), I(4)),
      "rotl(x & 0xF, -4)" => Call(IrIntrinsicOp.RotateLeft, IrType.U32, Mask(0xF), I(-4)),
      "rotl(x & 0xF, y)" => Call(IrIntrinsicOp.RotateLeft, IrType.U32, Mask(0xF), new IrConvert(IrType.I32, R(Y))),
      "bitreverse(x & 0xF)" => Call(IrIntrinsicOp.BitReverse, IrType.U32, Mask(0xF)),
      "byteswap(x & 0xFF)" => Call(IrIntrinsicOp.ByteSwap, IrType.U32, Mask(0xFF)),
      "popcount(x)" => Call(IrIntrinsicOp.PopCount, IrType.I32, R(X)),
      "popcount(0xFF)" => Call(IrIntrinsicOp.PopCount, IrType.I32, K(0xFF)),
      "lzcount(b)" => Call(IrIntrinsicOp.LeadingZeroCount, IrType.I32, R(_b)),
      "tzcount(l)" => Call(IrIntrinsicOp.TrailingZeroCount, IrType.I32, R(_l)),
      "parity(x)" => Call(IrIntrinsicOp.Parity, IrType.I32, R(X)),
      "max(x, y)" => Call(IrIntrinsicOp.Max, IrType.U32, R(X), R(Y)),
      "c ? x | 1 : x | 3" => new IrConditional(R(C), Op(IrBinaryOp.Or, R(X), K(1)), Op(IrBinaryOp.Or, R(X), K(3))),
      "x == x | 1 ? 4 : 5" => new IrConditional(Op(IrBinaryOp.Equal, R(X), Op(IrBinaryOp.Or, R(X), K(1))), K(4), K(5)),
      "1 < 2 ? 4 : 5" => new IrConditional(Op(IrBinaryOp.Less, K(1), K(2)), K(4), K(5)),
      "1 > 2 ? 4 : 5" => new IrConditional(Op(IrBinaryOp.Greater, K(1), K(2)), K(4), K(5)),
      "(x & 12) == 5" => Op(IrBinaryOp.Equal, Mask(12), K(5)),
      "(x | 1) != 0" => Op(IrBinaryOp.NotEqual, Op(IrBinaryOp.Or, R(X), K(1)), K(0)),
      "c" => R(C),
      "x == y" => Op(IrBinaryOp.Equal, R(X), R(Y)),
      "-checked (i << 2)" => new IrUnary(IrUnaryOp.NegateChecked, Op(IrBinaryOp.ShiftLeft, R(_i), I(2))),
      "(u8) x + (u8) y" => Op(IrBinaryOp.Add, Unsigned(R(X), IrType.U8), Unsigned(R(Y), IrType.U8)),
      _ => new IrConst(IrType.String, 0)
    };

    var fact = FactOf(parsed);
    var expected = width == 0 ? Bits.Unknown : new Bits(width, zeros & Bits.Mask(width), ones & Bits.Mask(width));
    Assert.That(fact.IsUnknown && expected.IsUnknown || fact == expected, Is.True, $"{expression}: {fact}, expected {expected}");
  }

  [Test]
  public void APointNoExecutionReaches_IsUnreachableForEveryValue() {
    var inner = Block(new IrReturn(K(1)));
    var never = Op(IrBinaryOp.Equal, Mask(1), K(2));
    var function = Function([X, _i], new IrIf(never, inner, null), new IrReturn(K(0)));
    var analysis = new KnownBitsAnalysis(function);
    var point = ProgramPoint.Entry(inner);

    Assert.That(analysis.At(R(X), point), Is.EqualTo(Bits.Unreachable));
    Assert.That(analysis.At(Op(IrBinaryOp.Add, R(X), K(1)), point), Is.EqualTo(Bits.Unreachable));
    Assert.That(analysis.Decide(Op(IrBinaryOp.Equal, R(X), K(1)), point), Is.EqualTo(Truth.Unknown));
  }

  [Test]
  public void ADivisionOfVariablesWithKnownValues_IsFoldedWithThoseValues() {
    var a = new IrLocal("a", IrType.U32);
    var s = new IrLocal("s", IrType.I32);
    var w = new IrLocal("w", IrType.U64);
    var function = Function([], new IrDeclare(a, K(7)), new IrDeclare(s, I(-7)), new IrDeclare(w, new IrConst(IrType.U64, -2)), new IrReturn(K(0)));
    var analysis = new KnownBitsAnalysis(function);
    var point = new ProgramPoint(function.Body, 3);

    Assert.That(analysis.At(Op(IrBinaryOp.Divide, R(a), K(2)), point), Is.EqualTo(Bits.Constant(32, 3)));
    Assert.That(analysis.At(Op(IrBinaryOp.Divide, R(s), I(2)), point), Is.EqualTo(Bits.Constant(32, -3)));
    Assert.That(analysis.At(Op(IrBinaryOp.Remainder, R(w), new IrConst(IrType.U64, 10)), point), Is.EqualTo(Bits.Constant(64, 4)));
    Assert.That(analysis.At(Call(IrIntrinsicOp.PopCount, IrType.I32, R(a)), point), Is.EqualTo(Bits.Constant(32, 3)));
  }

  // Refinement on edges

  [Test]
  public void AMaskTest_RefinesTheBitsOnItsTrueEdge() {
    var then = Block(new IrReturn(R(X)));
    var otherwise = Block(new IrReturn(R(X)));
    var function = Function([X], new IrIf(Op(IrBinaryOp.Equal, Mask(3), K(0)), then, otherwise));
    var analysis = new KnownBitsAnalysis(function);

    Assert.That(analysis.At(R(X), ProgramPoint.Entry(then)), Is.EqualTo(Of(32, 0x3, 0)));
    Assert.That(analysis.At(R(X), ProgramPoint.Entry(otherwise)), Is.EqualTo(Bits.None(32)));
  }

  [Test]
  public void AnEquality_GivesTheVariableTheValuesBits_OnEitherSideAndEdge() {
    var then = Block(new IrReturn(R(X)));
    var otherwise = Block(new IrReturn(R(X)));
    var equal = Function([X, Y], new IrIf(Op(IrBinaryOp.Equal, K(0x30), R(X)), then, null), new IrReturn(K(0)));
    var unequal = Function([X, Y], new IrIf(Op(IrBinaryOp.NotEqual, R(X), Op(IrBinaryOp.Or, R(Y), K(1))), Block(), otherwise), new IrReturn(K(0)));

    Assert.That(new KnownBitsAnalysis(equal).At(R(X), ProgramPoint.Entry(then)), Is.EqualTo(Bits.Constant(32, 0x30)));
    Assert.That(new KnownBitsAnalysis(unequal).At(R(X), ProgramPoint.Entry(otherwise)), Is.EqualTo(Of(32, 0, 1)));
  }

  [Test]
  public void AMaskOnTheLeft_AndTruthValues_AndLogicalConditions_RefineToo() {
    var then = Block(new IrReturn(R(X)));
    var both = Op(IrBinaryOp.LogicalAnd, Op(IrBinaryOp.Equal, Op(IrBinaryOp.And, K(0xF0), R(X)), K(0x30)), R(C));
    var function = Function([X, C], new IrIf(both, then, null), new IrReturn(K(0)));
    var analysis = new KnownBitsAnalysis(function);
    var orElse = Block(new IrReturn(R(X)));
    var either = Function([X, C], new IrIf(new IrUnary(IrUnaryOp.LogicalNot, Op(IrBinaryOp.LogicalOr, R(C), Op(IrBinaryOp.NotEqual, R(X), K(4)))), orElse, null), new IrReturn(K(0)));

    Assert.That(analysis.At(R(X), ProgramPoint.Entry(then)), Is.EqualTo(Of(32, 0xC0, 0x30)));
    Assert.That(analysis.At(R(C), ProgramPoint.Entry(then)), Is.EqualTo(Bits.Constant(1, 1)));
    Assert.That(new KnownBitsAnalysis(either).At(R(X), ProgramPoint.Entry(orElse)), Is.EqualTo(Bits.Constant(32, 4)));
    Assert.That(new KnownBitsAnalysis(either).At(R(C), ProgramPoint.Entry(orElse)), Is.EqualTo(Bits.Constant(1, 0)));
  }

  [Test]
  public void AConditionItCannotUse_LeavesTheStateAlone() {
    var then = Block(new IrReturn(R(X)));
    var function = Function([X, Y], new IrIf(Op(IrBinaryOp.Equal, Op(IrBinaryOp.Add, R(X), R(Y)), K(4)), then, null), new IrReturn(K(0)));
    var masked = Function([X, Y], new IrIf(Op(IrBinaryOp.Equal, Op(IrBinaryOp.And, R(X), R(Y)), K(4)), then, null), new IrReturn(K(0)));
    var ordered = Function([X], new IrIf(Op(IrBinaryOp.Less, R(X), K(4)), then, null), new IrReturn(K(0)));

    Assert.That(new KnownBitsAnalysis(function).At(R(X), ProgramPoint.Entry(then)), Is.EqualTo(Bits.None(32)));
    Assert.That(new KnownBitsAnalysis(masked).At(R(X), ProgramPoint.Entry(then)), Is.EqualTo(Bits.None(32)));
    Assert.That(new KnownBitsAnalysis(ordered).At(R(X), ProgramPoint.Entry(then)), Is.EqualTo(Bits.None(32)));
  }

  /// <summary>Row 10: a point dominated by <c>(x &amp; 1) == 0</c> and <c>(x &amp; 1) == 1</c>.</summary>
  [Test]
  public void ContradictoryRefinements_AreUnreachable() {
    var inner = Block(new IrReturn(R(X)));
    var function = Function([X], new IrIf(Op(IrBinaryOp.Equal, Mask(1), K(0)), Block(new IrIf(Op(IrBinaryOp.Equal, Mask(1), K(1)), inner, null)), null), new IrReturn(K(0)));

    Assert.That(new KnownBitsAnalysis(function).At(R(X), ProgramPoint.Entry(inner)), Is.EqualTo(Bits.Unreachable));
  }

  [Test]
  public void AJoin_KeepsWhatBothBranchesAgreeOn() {
    var r = new IrLocal("r", IrType.U8);
    var body = Function([C],
      new IrDeclare(r, new IrConst(IrType.U8, 0x12)),
      new IrIf(R(C), Block(new IrAssign(r, new IrConst(IrType.U8, 0x32))), null),
      new IrReturn(K(0)));

    Assert.That(new KnownBitsAnalysis(body).At(R(r), new ProgramPoint(body.Body, 2)), Is.EqualTo(Of(8, 0xCD, 0x12)));
  }

  // Deciding

  [Test]
  public void AnImpossibleEquality_IsDecided_APossibleOneIsNot() {
    var a = new IrLocal("a", IrType.U32);
    var function = Function([X], new IrDeclare(a, Mask(12)), new IrReturn(K(0)));
    var analysis = new KnownBitsAnalysis(function);
    var point = new ProgramPoint(function.Body, 1);

    Assert.That(analysis.Decide(Op(IrBinaryOp.Equal, R(a), K(5)), point), Is.EqualTo(Truth.False));
    Assert.That(analysis.Decide(Op(IrBinaryOp.Equal, R(a), K(4)), point), Is.EqualTo(Truth.Unknown));
    Assert.That(analysis.Decide(Op(IrBinaryOp.NotEqual, R(a), K(5)), point), Is.EqualTo(Truth.True));
    Assert.That(analysis.Decide(Op(IrBinaryOp.Equal, K(4), K(4)), point), Is.EqualTo(Truth.True));
  }

  [TestCase(IrBinaryOp.Less, 16, "True")]
  [TestCase(IrBinaryOp.Less, 15, "Unknown")]
  [TestCase(IrBinaryOp.Less, 0, "False")]
  [TestCase(IrBinaryOp.LessOrEqual, 15, "True")]
  [TestCase(IrBinaryOp.LessOrEqual, 14, "Unknown")]
  [TestCase(IrBinaryOp.Greater, 15, "False")]
  [TestCase(IrBinaryOp.Greater, 14, "Unknown")]
  [TestCase(IrBinaryOp.GreaterOrEqual, 0, "True")]
  [TestCase(IrBinaryOp.GreaterOrEqual, 16, "False")]
  [TestCase(IrBinaryOp.GreaterOrEqual, 8, "Unknown")]
  public void AnUnsignedOrdering_IsDecidedByTheExtremeValues(IrBinaryOp op, long bound, string expected) {
    Assert.That(Decide(Op(op, Mask(15), K(bound))), Is.EqualTo(Enum.Parse<Truth>(expected)));
  }

  [Test]
  public void TheExtremeValues_DecideFromBothSides() {
    Assert.That(Decide(Op(IrBinaryOp.Greater, Op(IrBinaryOp.Or, R(X), K(16)), Mask(15))), Is.EqualTo(Truth.True));
    Assert.That(Decide(Op(IrBinaryOp.LessOrEqual, Op(IrBinaryOp.Or, R(X), K(16)), Mask(15))), Is.EqualTo(Truth.False));
  }

  [Test]
  public void SignedOrderingsFloatsAndLogicalOperators_AreDecidedOnlyWhereTheBitsTell() {
    Assert.That(Decide(Op(IrBinaryOp.Less, R(_i), I(0))), Is.EqualTo(Truth.Unknown));
    Assert.That(Decide(Op(IrBinaryOp.Less, new IrConst(IrType.F64, 0), new IrConst(IrType.F64, 0))), Is.EqualTo(Truth.Unknown));
    var impossible = Op(IrBinaryOp.Equal, Mask(12), K(5));
    var certain = Op(IrBinaryOp.NotEqual, Mask(12), K(5));
    Assert.That(Decide(Op(IrBinaryOp.LogicalAnd, impossible, R(C))), Is.EqualTo(Truth.False));
    Assert.That(Decide(Op(IrBinaryOp.LogicalOr, R(C), certain)), Is.EqualTo(Truth.True));
    Assert.That(Decide(Op(IrBinaryOp.LogicalAnd, certain, certain)), Is.EqualTo(Truth.True));
    Assert.That(Decide(Op(IrBinaryOp.LogicalOr, impossible, impossible)), Is.EqualTo(Truth.False));
    Assert.That(Decide(Op(IrBinaryOp.LogicalAnd, certain, R(C))), Is.EqualTo(Truth.Unknown));
    Assert.That(Decide(new IrUnary(IrUnaryOp.LogicalNot, impossible)), Is.EqualTo(Truth.True));
    Assert.That(Decide(new IrUnary(IrUnaryOp.LogicalNot, R(C))), Is.EqualTo(Truth.Unknown));
    Assert.That(Decide(new IrConst(IrType.Bool, 1)), Is.EqualTo(Truth.True));
    Assert.That(Decide(new IrConst(IrType.Bool, 0)), Is.EqualTo(Truth.False));
    Assert.That(Decide(R(C)), Is.EqualTo(Truth.Unknown));
  }

  private static Truth Decide(IrExpr comparison) {
    var function = Function([X, _i, C], new IrReturn(K(0)));
    return new KnownBitsAnalysis(function).Decide(comparison, ProgramPoint.Entry(function.Body));
  }

  // 11 - what it does not model

  [Test]
  public void ACallResult_IsUnknown() {
    Assert.That(FactOf(new IrCall("g", IrType.U32, [])), Is.EqualTo(Bits.None(32)));
    Assert.That(FactOf(new IrUnary(IrUnaryOp.Negate, new IrConst(IrType.F64, 0))), Is.EqualTo(Bits.Unknown));
  }

  // 2 - the cases of PB-Compiler's IrKnownBitsAnalysisTests and KnownBitsSimplifyTests

  [Test]
  public void PbCompilerCases_KnowAtLeastTheBitsPbCompilerKnows() {
    var y = new IrLocal("y", IrType.I32);
    var n = new IrLocal("n", IrType.I32);
    var small = new IrLocal("s", IrType.I8);
    var function = Function([y, n, small], new IrReturn(K(0)));
    var analysis = new KnownBitsAnalysis(function);
    var entry = ProgramPoint.Entry(function.Body);
    Bits At(IrExpr value) => analysis.At(value, entry);

    // IrKnownBitsAnalysisTests: x & 0xFFFFFF00 has its low byte zero, x | 0xFF its low byte one, a zero extension its upper bits zero.
    Assert.That(At(Op(IrBinaryOp.And, R(y), I(unchecked((int)0xFFFFFF00u)))).AreZero(0xFF), Is.True);
    Assert.That(At(Op(IrBinaryOp.Or, R(y), I(0xFF))).AreOne(0xFF), Is.True);
    Assert.That(At(new IrConvert(IrType.U32, new IrConvert(IrType.U8, R(small)))).AreZero(0xFFFFFF00), Is.True);
    // KnownBitsSimplifyTests: (n * 4) & 3 is 0; (n & 7) & 15 is at most 7; (n & 12) = 5 never holds; (n * 3) & 1 and (n & 12) = 4 are open.
    Assert.That(At(Op(IrBinaryOp.And, Op(IrBinaryOp.MultiplyChecked, R(n), I(4)), I(3))), Is.EqualTo(Bits.Constant(32, 0)));
    Assert.That(At(Op(IrBinaryOp.And, Op(IrBinaryOp.And, R(n), I(7)), I(15))).AreZero(~new BigInteger(7)), Is.True);
    Assert.That(analysis.Decide(Op(IrBinaryOp.Equal, Op(IrBinaryOp.And, R(n), I(12)), I(5)), entry), Is.EqualTo(Truth.False));
    Assert.That(At(Op(IrBinaryOp.And, Op(IrBinaryOp.MultiplyChecked, R(n), I(3)), I(1))).IsConstant, Is.False);
    Assert.That(analysis.Decide(Op(IrBinaryOp.Equal, Op(IrBinaryOp.And, R(n), I(12)), I(4)), entry), Is.EqualTo(Truth.Unknown));
  }

  [Test]
  public void AnImportedCSharpMethod_IsAnalysed() {
    var function = Imported("public static byte F(byte x) { byte r = (byte)((x & 0x0F) | 0x30); return r; }", "F");
    var facts = new ValueFacts(function).Add(new KnownBitsAnalysis(function));
    var r = function.Locals.Single(local => local.Name == "r");

    Assert.That(facts.KnownBitsAt(new IrLocalRef(r), new ProgramPoint(function.Body, function.Body.Statements.Count - 1)), Is.EqualTo(Of(8, 0xC0, 0x30)));
  }

  // The facade, the manager and the arguments

  [Test]
  public void TheFacadeAndTheManager_ServeTheDomain() {
    var a = new IrLocal("a", IrType.U32);
    var function = Function([X], new IrDeclare(a, Mask(12)), new IrReturn(K(0)));
    var point = new ProgramPoint(function.Body, 1);
    var manager = new AnalysisManager(function).Provide(KnownBitsAnalysis.Key);

    Assert.That(manager.Facts.KnownBitsAt(R(a), point), Is.EqualTo(Of(32, 0xFFFFFFF3L, 0)));
    Assert.That(manager.Facts.Decide(Op(IrBinaryOp.Equal, R(a), K(5)), point), Is.EqualTo(Truth.False));
    Assert.That(new ValueFacts(function).KnownBitsAt(R(a), point), Is.EqualTo(Bits.Unknown));
    Assert.That(KnownBitsAnalysis.Key.Name, Is.EqualTo("known-bits"));
    Assert.That(new KnownBitsAnalysis(function).Explain(R(a), point).Because, Has.Count.EqualTo(1));
    Assert.That(() => KnownBitsFacts.KnownBitsAt(null!, R(a), point), Throws.ArgumentNullException);
    Assert.That(() => KnownBitsAnalysis.WidthOf(null!), Throws.ArgumentNullException);
    Assert.That((KnownBitsAnalysis.WidthOf(IrType.U64), KnownBitsAnalysis.WidthOf(IrType.Bool), KnownBitsAnalysis.WidthOf(IrType.F64)), Is.EqualTo((64, 1, 0)));
  }

  // 12 - soundness under execution

  /// <summary>Known bits hold on every run of 25 random functions, 16 inputs each.</summary>
  [Test]
  public void KnownBitsAreSoundOnRandomFunctions() => AssertSound(25);

  /// <summary>Known bits hold on every run of 10 000 random functions from seed 303, 16 inputs each.</summary>
  [Test, Category("Slow")]
  public void KnownBitsAreSoundOnTenThousandRandomFunctions() => AssertSound(10_000);

  private static void AssertSound(int functions) {
    var violations = 0;
    for (var index = 0; index < functions; ++index) {
      var function = RandomIr.Generate(303 + index);
      var facts = new ValueFacts(function).Add(new KnownBitsAnalysis(function));
      var locals = function.Parameters.Concat(function.Locals).ToList();
      foreach (var block in Blocks(function))
        for (var statement = 0; statement <= block.Statements.Count; ++statement) {
          var point = new ProgramPoint(block, statement);
          foreach (var local in locals.Where(local => facts.Layout.Defined(local, point)))
            facts.Get<Bits>(local, point);
        }

      var random = new Random(index);
      violations += FactChecker.Run(facts, [.. Enumerable.Range(0, 16).Select(_ => new object[] { (uint)random.Next(0, 9), (uint)random.Next() })]).Count;
    }

    Assert.That(violations, Is.Zero);
  }

}
