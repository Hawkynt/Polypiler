using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Checking;
using Polypiler.Core.Analysis.FloatDomain;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.IR;
using static Polypiler.Tests.Analysis.AnalysisIr;

namespace Polypiler.Tests.Analysis;

/// <summary>The float-domain analysis (#347): transfer through the IR, edges, deciding, the facade and soundness under execution.</summary>
[TestFixture]
public sealed class FloatDomainAnalysisTests {

  private static readonly IrLocal _x = new("x", IrType.F64);
  private static readonly IrLocal _y = new("y", IrType.F64);
  private static readonly IrLocal _r = new("r", IrType.F64);
  private static readonly IrLocal _s = new("s", IrType.F32);
  private static readonly IrLocal _byte = new("b", IrType.U8);
  private static readonly IrLocal _int = new("k", IrType.I32);

  private static IrExpr F(double value) => new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, value));

  private static IrExpr Call(IrIntrinsicOp op, params IrExpr[] arguments) => new IrIntrinsic(op, IrType.F64, arguments);

  private static IrExpr Test(IrIntrinsicOp op, IrExpr argument) => new IrIntrinsic(op, IrType.Bool, [argument]);

  private static IrExpr ToDouble(IrExpr value) => new IrConvert(IrType.F64, value, IrConversion.Wrap);

  /// <summary>The fact of <c>r = value</c> before the return of a function over <c>x</c>, <c>y</c>, <c>b</c> and <c>k</c>.</summary>
  private static FloatFact Of(IrExpr value) {
    var function = Function([_x, _y, _byte, _int], new IrDeclare(_r, value), new IrReturn(K(0)));
    return new FloatDomainAnalysis(function).At(R(_r), new ProgramPoint(function.Body, 1));
  }

  /// <summary>The fact of <c>x</c> and the answer to a query at the entry of the then (or else) block of <c>if (condition)</c>.</summary>
  private static (FloatFact Fact, Truth Answer) OnEdge(IrExpr condition, bool then, IrExpr? query = null, params IrStmt[] before) {
    var (yes, no) = (Block(), Block());
    var function = Function([_x, _y, _byte, _int], [.. before, new IrIf(condition, yes, no), new IrReturn(K(0))]);
    var analysis = new FloatDomainAnalysis(function);
    var point = ProgramPoint.Entry(then ? yes : no);
    return (analysis.At(R(_x), point), query is null ? Truth.Unknown : analysis.Decide(query, point));
  }

  // 1 - the byte

  [Test]
  public void AConvertedByte_IsExactIntegralAndDecided() {
    var function = Function([_byte], new IrDeclare(_r, ToDouble(R(_byte))), new IrReturn(K(0)));
    var analysis = new FloatDomainAnalysis(function);
    var point = new ProgramPoint(function.Body, 1);

    Assert.Multiple(() => {
      Assert.That(analysis.At(R(_r), point), Is.EqualTo(new FloatFact(FloatClass.PosZero | FloatClass.PosNormal, 0, 255, true)));
      Assert.That(analysis.Decide(Op(IrBinaryOp.LessOrEqual, R(_r), F(255)), point), Is.EqualTo(Truth.True));
      Assert.That(analysis.Decide(Op(IrBinaryOp.Less, R(_r), F(255)), point), Is.EqualTo(Truth.Unknown));
      Assert.That(analysis.Decide(Op(IrBinaryOp.Greater, R(_r), F(255)), point), Is.EqualTo(Truth.False));
      Assert.That(analysis.Decide(Test(IrIntrinsicOp.IsNaN, R(_r)), point), Is.EqualTo(Truth.False));
      Assert.That(analysis.Decide(Test(IrIntrinsicOp.IsInteger, R(_r)), point), Is.EqualTo(Truth.True));
    });
  }

  // 2 - the cases of PB-Compiler's FpDomainSpecializationTests: sitofp((n & 63) - 32) and uitofp(n & 511)

  [Test]
  public void TheDomainsOfPbCompilersLookupTables_AreTheIntegerRanges() {
    var signed = ToDouble(Op(IrBinaryOp.Subtract, Op(IrBinaryOp.And, R(_int), new IrConst(IrType.I32, 63)), new IrConst(IrType.I32, 32)));
    var masked = new IrLocal("n", IrType.U32);
    var function = Function([masked], new IrDeclare(_r, ToDouble(Op(IrBinaryOp.And, R(masked), K(511)))), new IrReturn(K(0)));

    Assert.Multiple(() => {
      Assert.That(Of(signed), Is.EqualTo(new FloatFact(FloatClass.NegNormal | FloatClass.PosZero | FloatClass.PosNormal, -32, 31, true)));
      Assert.That(new FloatDomainAnalysis(function).At(R(_r), new ProgramPoint(function.Body, 1)), Is.EqualTo(new FloatFact(FloatClass.PosZero | FloatClass.PosNormal, 0, 511, true)));
    });
  }

  // The class facts of the feature's outline

  [Test]
  public void TheClassFacts_OfTheFeature() {
    (bool, bool, bool) Classes(IrExpr value) => Of(value) is var fact ? (fact.CanBeNaN, fact.CanBeNegativeZero, fact.CanBeNegative) : default;
    Assert.Multiple(() => {
      Assert.That(Classes(Call(IrIntrinsicOp.Abs, R(_x))), Is.EqualTo((true, false, false)));
      Assert.That(Classes(Op(IrBinaryOp.Multiply, R(_x), R(_x))), Is.EqualTo((true, false, false)));
      Assert.That(Classes(Op(IrBinaryOp.Multiply, R(_x), R(_y))), Is.EqualTo((true, true, true)));
      Assert.That(Classes(Call(IrIntrinsicOp.Sqrt, R(_x))), Is.EqualTo((true, true, false)));
      Assert.That(Classes(ToDouble(R(_int))), Is.EqualTo((false, false, true)));
      Assert.That(Classes(Call(IrIntrinsicOp.Sqrt, ToDouble(R(_byte)))), Is.EqualTo((false, false, false)));
      Assert.That(Classes(Op(IrBinaryOp.Add, R(_x), F(1))), Is.EqualTo((true, false, true)));
      Assert.That(Classes(new IrUnary(IrUnaryOp.Negate, ToDouble(R(_byte)))), Is.EqualTo((false, true, true)));
    });
  }

  [Test]
  public void InfinityMinusInfinity_IsAccountedFor() {
    var function = Function([_x], new IrDeclare(_y, Op(IrBinaryOp.Divide, F(1), R(_x))), new IrDeclare(_r, Op(IrBinaryOp.Subtract, R(_y), R(_y))), new IrReturn(K(0)));
    Assert.That(new FloatDomainAnalysis(function).At(R(_r), new ProgramPoint(function.Body, 2)).CanBeNaN, Is.True);
  }

  [Test]
  public void TheIntrinsics_PassOnTheirFacts() {
    var bytes = ToDouble(R(_byte));
    Assert.Multiple(() => {
      Assert.That(Of(Call(IrIntrinsicOp.CopySign, bytes, F(-1))), Is.EqualTo(FloatFact.Of(FloatClass.NegZero | FloatClass.NegNormal, -255, 0, true)));
      Assert.That(Of(Call(IrIntrinsicOp.FusedMultiplyAdd, bytes, F(2), F(1))), Is.EqualTo(FloatFact.Of(FloatClass.PosNormal, 1, 511, false)));
      Assert.That(Of(Call(IrIntrinsicOp.Min, bytes, F(10))).Max, Is.EqualTo(10));
      Assert.That(Of(Call(IrIntrinsicOp.Max, bytes, F(10))).Min, Is.EqualTo(10));
      Assert.That(Of(Call(IrIntrinsicOp.MinNumber, R(_x), bytes)).CanBeNaN, Is.False);
      Assert.That(Of(Call(IrIntrinsicOp.MaxMagnitude, R(_x), bytes)).CanBeNaN, Is.True);
      Assert.That(Of(Call(IrIntrinsicOp.Floor, Op(IrBinaryOp.Divide, bytes, F(2)))), Is.EqualTo(FloatFact.Of(FloatClass.PosZero | FloatClass.PosNormal, 0, 127, true)));
      Assert.That(Of(Call(IrIntrinsicOp.Ceiling, R(_x))).Integral, Is.True);
      Assert.That(Of(Call(IrIntrinsicOp.Truncate, R(_x))).CanBeNegativeZero, Is.True);
      Assert.That(Of(Call(IrIntrinsicOp.RoundEven, F(2.5))).Max, Is.EqualTo(2));
      Assert.That(Of(Call(IrIntrinsicOp.RoundAway, F(2.5))).Max, Is.EqualTo(3));
      Assert.That(Of(Call(IrIntrinsicOp.RoundHalfUp, F(-0.5))).Classes, Is.EqualTo(FloatClass.NegZero));
      Assert.That(Of(Call(IrIntrinsicOp.Exp, R(_x))).CanBeNegative, Is.False);
      Assert.That(Of(Call(IrIntrinsicOp.Exp2, bytes)).CanBeNaN, Is.False);
      Assert.That(Of(Call(IrIntrinsicOp.Exp10, R(_x))).IsNonNegative, Is.False);
      Assert.That(Of(Call(IrIntrinsicOp.Hypot, R(_x), R(_y))).CanBeNegative, Is.False);
      Assert.That(Of(Call(IrIntrinsicOp.Cosh, bytes)), Is.EqualTo(FloatFact.Of(FloatClass.PosNormal | FloatClass.PosInfinity, 1, null, false)));
      Assert.That(Of(Call(IrIntrinsicOp.Acos, R(_x))).CanBeNegative, Is.False);
      Assert.That(Of(Call(IrIntrinsicOp.Sin, bytes)), Is.EqualTo(FloatFact.Unknown));
      Assert.That(Of(Op(IrBinaryOp.Remainder, bytes, F(0))).Classes, Is.EqualTo(FloatClass.NaN | FloatClass.PosZero).Or.EqualTo(FloatClass.NaN));
    });
  }

  [Test]
  public void Conversions_BetweenTheFormatsAndFromIntegers() {
    var narrowed = new IrConvert(IrType.F32, F(1e39), IrConversion.Wrap);
    var function = Function([_x], new IrDeclare(_s, narrowed), new IrDeclare(_r, ToDouble(R(_s))), new IrReturn(K(0)));
    var analysis = new FloatDomainAnalysis(function);
    Assert.Multiple(() => {
      Assert.That(analysis.At(R(_s), new ProgramPoint(function.Body, 2)).Classes, Is.EqualTo(FloatClass.PosInfinity));
      Assert.That(analysis.At(R(_r), new ProgramPoint(function.Body, 2)).Classes, Is.EqualTo(FloatClass.PosInfinity));
      Assert.That(Of(ToDouble(new IrConst(IrType.I64, long.MaxValue))).Max, Is.EqualTo(9223372036854775808.0));
      // 2^64 - 1 lies between two doubles: the fact is the interval of both, whichever way a conversion rounds.
      Assert.That((Of(ToDouble(new IrConst(IrType.U64, -1))).Min, Of(ToDouble(new IrConst(IrType.U64, -1))).Max), Is.EqualTo(((double?)18446744073709549568.0, (double?)18446744073709551616.0)));
      Assert.That(Of(new IrConvert(IrType.F64, new IrConvert(IrType.F64, R(_x), IrConversion.Wrap), IrConversion.Wrap)), Is.EqualTo(FloatFact.Unknown));
      Assert.That(Of(ToDouble(new IrBigConst(System.Numerics.BigInteger.One))), Is.EqualTo(FloatFact.Unknown));
      Assert.That(Of(new IrConvert(IrType.F64, new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, 1e-40)), IrConversion.Wrap)).Classes, Is.EqualTo(FloatClass.PosNormal));
    });
  }

  [Test]
  public void Constants_AndWhatTheDomainDoesNotSpeakOf() {
    var analysis = new FloatDomainAnalysis(Function([_x, _int], new IrDeclare(_r, F(0.5)), new IrReturn(K(0))));
    Assert.Multiple(() => {
      Assert.That(Of(F(-0.0)).Classes, Is.EqualTo(FloatClass.NegZero));
      Assert.That(Of(new IrConvert(IrType.F64, new IrConst(IrType.F32, IrOperators.Bits(IrType.F32, 1e-40)), IrConversion.Wrap)).Min, Is.EqualTo((double)1e-40f));
      Assert.That(Of(new IrConditional(Op(IrBinaryOp.Greater, R(_x), F(0)), F(1), F(2))), Is.EqualTo(FloatFact.Of(FloatClass.PosNormal, 1, 2, true)));
      Assert.That(Of(new IrConditional(Op(IrBinaryOp.Greater, F(1), F(0)), F(1), F(2))), Is.EqualTo(FloatFact.Constant(1.0)));
      Assert.That(Of(new IrConditional(Op(IrBinaryOp.Greater, F(-1), F(0)), F(1), F(2))), Is.EqualTo(FloatFact.Constant(2.0)));
      Assert.That(Of(Call(IrIntrinsicOp.Sign, R(_x)) with { Type = IrType.F64 }), Is.EqualTo(FloatFact.Unknown));
      Assert.That(analysis.At(R(_int), ProgramPoint.Entry(analysis.Function.Body)), Is.EqualTo(FloatFact.Unknown));
    });
  }

  // 8 - every comparison, both edges

  [TestCase(IrBinaryOp.Greater, true, FloatClass.PosSubnormal | FloatClass.PosNormal | FloatClass.PosInfinity)]
  [TestCase(IrBinaryOp.GreaterOrEqual, true, FloatClasses.SignClear | FloatClass.NegZero)]
  [TestCase(IrBinaryOp.Less, true, FloatClasses.Negative)]
  [TestCase(IrBinaryOp.LessOrEqual, true, FloatClasses.SignSet | FloatClass.PosZero)]
  [TestCase(IrBinaryOp.Equal, true, FloatClasses.Zero)]
  [TestCase(IrBinaryOp.NotEqual, false, FloatClasses.Zero)]
  [TestCase(IrBinaryOp.Greater, false, FloatClass.All)]
  [TestCase(IrBinaryOp.Less, false, FloatClass.All)]
  [TestCase(IrBinaryOp.Equal, false, FloatClass.All)]
  [TestCase(IrBinaryOp.NotEqual, true, FloatClass.All)]
  public void AComparisonWithZero_NarrowsOnItsTrueEdgeOnly(IrBinaryOp op, bool then, FloatClass expected)
    => Assert.That(OnEdge(Op(op, R(_x), F(0)), then).Fact.Classes, Is.EqualTo(expected));

  [TestCase(IrBinaryOp.Greater, false, -1e300, 0)]
  [TestCase(IrBinaryOp.GreaterOrEqual, false, -1e300, -5e-324)]
  [TestCase(IrBinaryOp.Less, false, 0, 1e300)]
  [TestCase(IrBinaryOp.LessOrEqual, false, 5e-324, 1e300)]
  [TestCase(IrBinaryOp.Equal, false, -1e300, 1e300)]
  [TestCase(IrBinaryOp.NotEqual, true, -1e300, 1e300)]
  [TestCase(IrBinaryOp.Less, true, -1e300, -5e-324)]
  public void TheFalseEdge_NarrowsAnOperandThatCannotBeNaN(IrBinaryOp op, bool then, double min, double max) {
    var fact = OnEdge(Op(op, R(_x), F(0)), then, null, new IrAssign(_x, Call(IrIntrinsicOp.Max, F(-1e300), Call(IrIntrinsicOp.Min, F(1e300), Call(IrIntrinsicOp.MaxNumber, R(_y), F(0)))))).Fact;
    Assert.That((fact.Min, fact.Max, fact.CanBeNaN), Is.EqualTo(((double?)min, (double?)max, true)).Or.EqualTo(((double?)min, (double?)max, false)));
  }

  [Test]
  public void TheOtherOperand_IsNarrowedToo_AndAConstantBoundIsMirrored() {
    var (yes, _) = (Block(), Block());
    var function = Function([_x, _y], new IrIf(Op(IrBinaryOp.Less, F(1), R(_x)), yes, null), new IrReturn(K(0)));
    var bounded = Function([_x, _y], new IrIf(Op(IrBinaryOp.LessOrEqual, R(_x), R(_y)), Block(new IrIf(Op(IrBinaryOp.LessOrEqual, R(_y), F(3)), yes, null)), null), new IrReturn(K(0)));
    Assert.Multiple(() => {
      Assert.That(new FloatDomainAnalysis(function).At(R(_x), ProgramPoint.Entry(yes)).Min, Is.EqualTo(Math.BitIncrement(1.0)));
      Assert.That(new FloatDomainAnalysis(bounded).At(R(_y), ProgramPoint.Entry(yes)).Max, Is.EqualTo(3));
      Assert.That(new FloatDomainAnalysis(bounded).At(R(_y), ProgramPoint.Entry(yes)).CanBeNaN, Is.False);
    });
  }

  [Test]
  public void AnEqualityWithAnInfinity_KeepsTheInfinity() {
    Assert.Multiple(() => {
      Assert.That(OnEdge(Op(IrBinaryOp.Equal, R(_x), F(double.PositiveInfinity)), true).Fact.Classes, Is.EqualTo(FloatClass.PosInfinity));
      Assert.That(OnEdge(Op(IrBinaryOp.Equal, F(double.NegativeInfinity), R(_x)), true).Fact.Classes, Is.EqualTo(FloatClass.NegInfinity));
      Assert.That(OnEdge(Op(IrBinaryOp.Less, R(_x), F(double.NaN)), true).Fact, Is.EqualTo(FloatFact.Unreachable));
    });
  }

  // Deciding

  [Test]
  public void XEqualsX_IsTrueExactlyWhereXCannotBeNaN() {
    var same = Op(IrBinaryOp.Equal, R(_x), R(_x));
    Assert.Multiple(() => {
      Assert.That(OnEdge(Op(IrBinaryOp.Greater, R(_x), F(0)), true, same).Answer, Is.EqualTo(Truth.True));
      Assert.That(OnEdge(Op(IrBinaryOp.Greater, R(_x), F(0)), false, same).Answer, Is.EqualTo(Truth.Unknown));
      Assert.That(OnEdge(Test(IrIntrinsicOp.IsNaN, R(_x)), true, same).Answer, Is.EqualTo(Truth.False));
      Assert.That(OnEdge(Test(IrIntrinsicOp.IsNaN, R(_x)), true, Op(IrBinaryOp.NotEqual, R(_x), R(_x))).Answer, Is.EqualTo(Truth.True));
      Assert.That(OnEdge(Test(IrIntrinsicOp.IsNaN, R(_x)), false, Op(IrBinaryOp.NotEqual, R(_x), R(_x))).Answer, Is.EqualTo(Truth.False));
    });
  }

  [TestCase(IrBinaryOp.Less, 0.0, "True")]
  [TestCase(IrBinaryOp.Less, -2.0, "False")]
  [TestCase(IrBinaryOp.LessOrEqual, -1.0, "True")]
  [TestCase(IrBinaryOp.Greater, -1.0, "False")]
  [TestCase(IrBinaryOp.GreaterOrEqual, -2.0, "True")]
  [TestCase(IrBinaryOp.Equal, 5.0, "False")]
  [TestCase(IrBinaryOp.NotEqual, 5.0, "True")]
  [TestCase(IrBinaryOp.Equal, -1.0, "Unknown")]
  public void OrderedComparisons_AreDecidedFromDisjointIntervals(IrBinaryOp op, double bound, string expected) {
    // On the true edge of x <= -1 and x >= -2, x is in [-2, -1] and cannot be NaN.
    var condition = Op(IrBinaryOp.LogicalAnd, Op(IrBinaryOp.LessOrEqual, R(_x), F(-1)), Op(IrBinaryOp.GreaterOrEqual, R(_x), F(-2)));
    Assert.That(OnEdge(condition, true, Op(op, R(_x), F(bound))).Answer.ToString(), Is.EqualTo(expected));
  }

  [Test]
  public void AComparisonWithAPossibleNaN_IsNeverTrue_ButMayBeFalse() {
    Assert.Multiple(() => {
      Assert.That(OnEdge(Op(IrBinaryOp.Greater, R(_y), F(0)), true, Op(IrBinaryOp.Greater, R(_x), F(double.PositiveInfinity))).Answer, Is.EqualTo(Truth.False));
      Assert.That(OnEdge(Op(IrBinaryOp.Greater, R(_y), F(0)), true, Op(IrBinaryOp.LessOrEqual, R(_x), F(double.PositiveInfinity))).Answer, Is.EqualTo(Truth.Unknown));
      Assert.That(OnEdge(Op(IrBinaryOp.Greater, R(_y), F(0)), true, Op(IrBinaryOp.Less, R(_x), F(double.NaN))).Answer, Is.EqualTo(Truth.False));
      Assert.That(OnEdge(Op(IrBinaryOp.Greater, R(_y), F(0)), true, Op(IrBinaryOp.Equal, F(1), F(1))).Answer, Is.EqualTo(Truth.True));
      Assert.That(OnEdge(Op(IrBinaryOp.Greater, R(_y), F(0)), true, Op(IrBinaryOp.Equal, F(double.NaN), F(double.NaN))).Answer, Is.EqualTo(Truth.False));
    });
  }

  [Test]
  public void LogicalOperators_AreDecided() {
    var nan = Test(IrIntrinsicOp.IsNaN, R(_x));
    var finite = Test(IrIntrinsicOp.IsFinite, R(_x));
    Assert.Multiple(() => {
      Assert.That(OnEdge(nan, false, new IrUnary(IrUnaryOp.LogicalNot, nan)).Answer, Is.EqualTo(Truth.True));
      Assert.That(OnEdge(nan, false, Op(IrBinaryOp.LogicalAnd, nan, finite)).Answer, Is.EqualTo(Truth.False));
      Assert.That(OnEdge(nan, true, Op(IrBinaryOp.LogicalOr, nan, finite)).Answer, Is.EqualTo(Truth.True));
      Assert.That(OnEdge(nan, true, Op(IrBinaryOp.LogicalOr, finite, finite)).Answer, Is.EqualTo(Truth.False));
      Assert.That(OnEdge(nan, false, Op(IrBinaryOp.LogicalOr, finite, finite)).Answer, Is.EqualTo(Truth.Unknown));
      Assert.That(OnEdge(Op(IrBinaryOp.LogicalAnd, nan, nan), false, nan).Answer, Is.EqualTo(Truth.Unknown));
      Assert.That(OnEdge(Op(IrBinaryOp.LogicalOr, nan, finite), false, nan).Answer, Is.EqualTo(Truth.False));
      Assert.That(OnEdge(new IrUnary(IrUnaryOp.LogicalNot, nan), true, nan).Answer, Is.EqualTo(Truth.False));
      Assert.That(OnEdge(nan, true, Op(IrBinaryOp.Equal, K(1), K(1))).Answer, Is.EqualTo(Truth.Unknown));
    });
  }

  // Class tests

  [TestCase(IrIntrinsicOp.IsNaN, true, FloatClass.NaN)]
  [TestCase(IrIntrinsicOp.IsNaN, false, FloatClasses.Numbers)]
  [TestCase(IrIntrinsicOp.IsInfinity, true, FloatClasses.Infinity)]
  [TestCase(IrIntrinsicOp.IsFinite, true, FloatClasses.Finite)]
  [TestCase(IrIntrinsicOp.IsFinite, false, FloatClass.NaN | FloatClasses.Infinity)]
  [TestCase(IrIntrinsicOp.IsNormal, true, FloatClass.NegNormal | FloatClass.PosNormal)]
  [TestCase(IrIntrinsicOp.IsSubnormal, true, FloatClass.NegSubnormal | FloatClass.PosSubnormal)]
  [TestCase(IrIntrinsicOp.IsNegative, true, FloatClasses.SignSet | FloatClass.NaN)]
  [TestCase(IrIntrinsicOp.IsNegative, false, FloatClasses.SignClear | FloatClass.NaN)]
  [TestCase(IrIntrinsicOp.IsInteger, true, FloatClasses.Finite & ~FloatClass.NegSubnormal & ~FloatClass.PosSubnormal)]
  [TestCase(IrIntrinsicOp.IsInteger, false, FloatClass.All)]
  public void AClassTest_NarrowsTheClassesOnBothEdges(IrIntrinsicOp op, bool then, FloatClass expected)
    => Assert.That(OnEdge(Test(op, R(_x)), then).Fact.Classes, Is.EqualTo(expected));

  [Test]
  public void ClassTests_AreDecidedFromTheClasses() {
    var bytes = new IrAssign(_x, ToDouble(R(_byte)));
    Assert.Multiple(() => {
      Assert.That(OnEdge(Test(IrIntrinsicOp.IsNaN, R(_y)), true, Test(IrIntrinsicOp.IsFinite, R(_x)), bytes).Answer, Is.EqualTo(Truth.True));
      Assert.That(OnEdge(Test(IrIntrinsicOp.IsNaN, R(_y)), true, Test(IrIntrinsicOp.IsInfinity, R(_x)), bytes).Answer, Is.EqualTo(Truth.False));
      Assert.That(OnEdge(Test(IrIntrinsicOp.IsNaN, R(_y)), true, Test(IrIntrinsicOp.IsNegative, R(_x)), bytes).Answer, Is.EqualTo(Truth.False));
      Assert.That(OnEdge(Test(IrIntrinsicOp.IsNaN, R(_y)), true, Test(IrIntrinsicOp.IsSubnormal, R(_x)), bytes).Answer, Is.EqualTo(Truth.False));
      Assert.That(OnEdge(Test(IrIntrinsicOp.IsNaN, R(_y)), true, Test(IrIntrinsicOp.IsInteger, R(_y))).Answer, Is.EqualTo(Truth.False));
      Assert.That(OnEdge(Test(IrIntrinsicOp.IsNaN, R(_y)), true, Test(IrIntrinsicOp.IsInteger, R(_x))).Answer, Is.EqualTo(Truth.Unknown));
      Assert.That(OnEdge(Test(IrIntrinsicOp.IsNaN, R(_y)), true, Test(IrIntrinsicOp.IsNormal, R(_x))).Answer, Is.EqualTo(Truth.Unknown));
    });
  }

  // Loops and joins

  [Test]
  public void ALoopCounter_IsWidenedAndBoundedByItsExit() {
    var body = Block(new IrAssign(_r, Op(IrBinaryOp.Add, R(_r), F(1))));
    var function = Function([_x], new IrDeclare(_r, F(0)), new IrWhile(Op(IrBinaryOp.Less, R(_r), F(10)), body), new IrReturn(K(0)));
    var analysis = new FloatDomainAnalysis(function);
    var inside = analysis.At(R(_r), ProgramPoint.Entry(body));
    var after = analysis.At(R(_r), new ProgramPoint(function.Body, 2));

    Assert.Multiple(() => {
      Assert.That((inside.Min, inside.Max, inside.CanBeNaN), Is.EqualTo(((double?)0, (double?)Math.BitDecrement(10.0), false)));
      Assert.That((after.Min, after.CanBeNaN), Is.EqualTo(((double?)10, false)));
    });
  }

  // Facade, manager, budget

  [Test]
  public void TheFacadeAndTheManager_ServeTheDomain() {
    var function = Function([_byte], new IrDeclare(_r, ToDouble(R(_byte))), new IrReturn(K(0)));
    var point = new ProgramPoint(function.Body, 1);
    var manager = new AnalysisManager(function).Provide(FloatDomainAnalysis.Key);

    Assert.Multiple(() => {
      Assert.That(manager.Facts.FloatAt(R(_r), point).Max, Is.EqualTo(255));
      Assert.That(manager.Facts.Decide(Op(IrBinaryOp.Greater, R(_r), F(255)), point), Is.EqualTo(Truth.False));
      Assert.That(new ValueFacts(function).FloatAt(R(_r), point), Is.EqualTo(FloatFact.Unknown));
      Assert.That(FloatDomainAnalysis.Key.Name, Is.EqualTo("float-domain"));
      Assert.That(new FloatDomainAnalysis(function).Explain(R(_r), point).Because, Has.Count.EqualTo(1));
      Assert.That(() => FloatFacts.FloatAt(null!, R(_r), point), Throws.ArgumentNullException);
      Assert.That(() => FloatFormat.Of(null!), Throws.ArgumentNullException);
    });
  }

  [Test]
  public void AWalkOutOfItsBudget_IsUnknownThroughTheFacade() {
    var function = Function([_x], new IrDeclare(_r, F(1)), new IrReturn(K(0)));
    var facts = new ValueFacts(function).Add(new FloatDomainAnalysis(function, budget: 0));

    Assert.That(facts.FloatAt(R(_x), ProgramPoint.Entry(function.Body)), Is.EqualTo(FloatFact.Unknown));
    Assert.That(facts.Diagnostics.Single().ToString(), Does.StartWith("info PLY0301: analysis 'float-domain'"));
  }

  // 12 - soundness under execution

  /// <summary>Every fact holds on 25 random functions, 24 inputs each from the class grid and random bit patterns.</summary>
  [Test]
  public void FloatFactsAreSoundOnRandomFunctions() => AssertSound(25);

  /// <summary>Every fact holds on 5 000 random functions from seed 316.</summary>
  [Test, Category("Slow")]
  public void FloatFactsAreSoundOnFiveThousandRandomFunctions() => AssertSound(5_000);

  private static void AssertSound(int functions) {
    var violations = new List<string>();
    var claims = 0;
    for (var index = 0; index < functions; ++index) {
      var function = RandomFloatIr.Generate(316 + index);
      var facts = new ValueFacts(function).Add(new FloatDomainAnalysis(function));
      var locals = function.Parameters.Concat(function.Locals).Where(local => local.Type.IsFloat).ToList();
      foreach (var block in Blocks(function))
        for (var statement = 0; statement <= block.Statements.Count; ++statement) {
          var point = new ProgramPoint(block, statement);
          foreach (var local in locals.Where(local => facts.Layout.Defined(local, point))) {
            facts.Get<FloatFact>(R(local), point);
            ++claims;
          }
        }

      violations.AddRange(FactChecker.Run(facts, RandomFloatIr.Inputs(index, 24)).Select(diagnostic => $"seed {316 + index}: {diagnostic}"));
    }

    Assert.That((claims > 0, violations.Take(5)), Is.EqualTo((true, Enumerable.Empty<string>())));
  }

}
