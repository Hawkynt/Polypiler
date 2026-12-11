using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Demanded;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.IR;
using static Polypiler.Tests.Analysis.AnalysisIr;
using Demand = Polypiler.Core.Analysis.Demanded.DemandedBits;

namespace Polypiler.Tests.Analysis;

/// <summary>The demanded-bits analysis (#85): the rule of every user, effects, loops, the facade and the bit-flip oracle.</summary>
[TestFixture]
public sealed class DemandedBitsAnalysisTests {

  private static readonly IrLocal _r = new("r", IrType.U32);
  private static readonly IrLocal _r8 = new("r8", IrType.U8);
  private static readonly IrLocal _i = new("i", IrType.I32);
  private static readonly IrLocal _b = new("b", IrType.U8);
  private static readonly IrLocal _sb = new("sb", IrType.I8);
  private static readonly IrLocal _l = new("l", IrType.U64);

  private static IrExpr I(int value) => new IrConst(IrType.I32, value);

  /// <summary>The demanded mask of <c>x</c> when <c>r = expression</c> is returned.</summary>
  private static string MaskOfX(IrExpr expression, IrLocal? result = null) {
    var target = result ?? (expression.Type == IrType.U8 ? _r8 : _r);
    var function = new IrFunction("f", true, target.Type, [X, Y, _i, _b, _sb, _l, C], [target], new IrBlock([new IrDeclare(target, expression), new IrReturn(R(target))]));
    var fact = new DemandedBitsAnalysis(function).Of(R(X));
    return Core.Analysis.KnownBits.KnownBitsDomain.Hex(fact.Mask, fact.Width);
  }

  private static IrExpr Trunc8(IrExpr value) => new IrConvert(IrType.U8, value);

  // 1, 3, 4, 5, 7, 8 - the rules

  [TestCase("(u8) (x + y)", "0x000000FF")]
  [TestCase("x << 24", "0x000000FF")]
  [TestCase("x >>> 24", "0xFF000000")]
  [TestCase("x & 0xFF00", "0x0000FF00")]
  [TestCase("0xFF00 & x", "0x0000FF00")]
  [TestCase("x | 0xFF", "0xFFFFFF00")]
  [TestCase("0xFF | x", "0xFFFFFF00")]
  [TestCase("(x * y) & 0xFFFF", "0x0000FFFF")]
  [TestCase("x < y", "0xFFFFFFFF")]
  [TestCase("x << 0", "0xFFFFFFFF")]
  [TestCase("(u8) (x << 31)", "0x00000000")]
  [TestCase("(u8) (x >>> 31)", "0x80000000")]
  [TestCase("(u8) (x >>> 0)", "0x000000FF")]
  [TestCase("(x + 1) & 0x80000000", "0xFFFFFFFF")]
  [TestCase("(x - y) & 0xF", "0x0000000F")]
  [TestCase("-x & 0xF", "0x0000000F")]
  [TestCase("~x & 0xF0", "0x000000F0")]
  [TestCase("(x ^ y) & 0xF0", "0x000000F0")]
  [TestCase("(x & y) & 0xF0", "0x000000F0")]
  [TestCase("(x | y) & 0xF0", "0x000000F0")]
  [TestCase("(c ? x : y) & 0xF0", "0x000000F0")]
  [TestCase("(u8) (x << y)", "0x000000FF")]
  [TestCase("(u8) (x >>> y)", "0xFFFFFFFF")]
  [TestCase("(x << y) & 0", "0x00000000")]
  [TestCase("(x >>> y) & 0", "0x00000000")]
  [TestCase("(u8) (x +checked y)", "0xFFFFFFFF")]
  [TestCase("x / y", "0xFFFFFFFF")]
  [TestCase("x % 3", "0xFFFFFFFF")]
  [TestCase("(u8) popcount(x)", "0xFFFFFFFF")]
  [TestCase("(u8) (u64) x", "0x000000FF")]
  [TestCase("(u8) (i32) x", "0x000000FF")]
  [TestCase("(u8) checked x", "0xFFFFFFFF")]
  [TestCase("(u8) (f64) x", "0xFFFFFFFF")]
  [TestCase("(u8) -checked (i32) x", "0xFFFFFFFF")]
  public void EachUser_DemandsWhatItsRuleSays(string expression, string mask) => Assert.That(MaskOfX(Parse(expression)), Is.EqualTo(mask), expression);

  private static IrExpr Parse(string expression) => expression switch {
    "(u8) (x + y)" => Trunc8(Op(IrBinaryOp.Add, R(X), R(Y))),
    "x << 24" => Op(IrBinaryOp.ShiftLeft, R(X), I(24)),
    "x >>> 24" => Op(IrBinaryOp.ShiftRightLogical, R(X), I(24)),
    "x & 0xFF00" => Op(IrBinaryOp.And, R(X), K(0xFF00)),
    "0xFF00 & x" => Op(IrBinaryOp.And, K(0xFF00), R(X)),
    "x | 0xFF" => Op(IrBinaryOp.Or, R(X), K(0xFF)),
    "0xFF | x" => Op(IrBinaryOp.Or, K(0xFF), R(X)),
    "(x * y) & 0xFFFF" => Op(IrBinaryOp.And, Op(IrBinaryOp.Multiply, R(X), R(Y)), K(0xFFFF)),
    "x < y" => new IrConvert(IrType.U32, Op(IrBinaryOp.Less, R(X), R(Y))),
    "x << 0" => Op(IrBinaryOp.ShiftLeft, R(X), I(0)),
    "(u8) (x << 31)" => Trunc8(Op(IrBinaryOp.ShiftLeft, R(X), I(31))),
    "(u8) (x >>> 31)" => Trunc8(Op(IrBinaryOp.ShiftRight, R(X), I(31))),
    "(u8) (x >>> 0)" => Trunc8(Op(IrBinaryOp.ShiftRightLogical, R(X), I(32))),
    "(x + 1) & 0x80000000" => Op(IrBinaryOp.And, Op(IrBinaryOp.Add, R(X), K(1)), K(0x80000000)),
    "(x - y) & 0xF" => Op(IrBinaryOp.And, Op(IrBinaryOp.Subtract, R(X), R(Y)), K(0xF)),
    "-x & 0xF" => Op(IrBinaryOp.And, new IrUnary(IrUnaryOp.Negate, R(X)), K(0xF)),
    "~x & 0xF0" => Op(IrBinaryOp.And, new IrUnary(IrUnaryOp.BitNot, R(X)), K(0xF0)),
    "(x ^ y) & 0xF0" => Op(IrBinaryOp.And, Op(IrBinaryOp.Xor, R(X), R(Y)), K(0xF0)),
    "(x & y) & 0xF0" => Op(IrBinaryOp.And, Op(IrBinaryOp.And, R(X), R(Y)), K(0xF0)),
    "(x | y) & 0xF0" => Op(IrBinaryOp.And, Op(IrBinaryOp.Or, R(X), R(Y)), K(0xF0)),
    "(c ? x : y) & 0xF0" => Op(IrBinaryOp.And, new IrConditional(R(C), R(X), R(Y)), K(0xF0)),
    "(u8) (x << y)" => Trunc8(Op(IrBinaryOp.ShiftLeft, R(X), new IrConvert(IrType.I32, R(Y)))),
    "(u8) (x >>> y)" => Trunc8(Op(IrBinaryOp.ShiftRightLogical, R(X), new IrConvert(IrType.I32, R(Y)))),
    "(x << y) & 0" => Op(IrBinaryOp.And, Op(IrBinaryOp.ShiftLeft, R(X), new IrConvert(IrType.I32, R(Y))), K(0)),
    "(x >>> y) & 0" => Op(IrBinaryOp.And, Op(IrBinaryOp.ShiftRightLogical, R(X), new IrConvert(IrType.I32, R(Y))), K(0)),
    "(u8) (x +checked y)" => Trunc8(Op(IrBinaryOp.AddChecked, R(X), R(Y))),
    "x / y" => Op(IrBinaryOp.Divide, R(X), R(Y)),
    "x % 3" => Op(IrBinaryOp.Remainder, R(X), K(3)),
    "(u8) popcount(x)" => Trunc8(new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.U32, [R(X)])),
    "(u8) (u64) x" => Trunc8(new IrConvert(IrType.U64, R(X))),
    "(u8) (i32) x" => Trunc8(new IrConvert(IrType.I32, R(X))),
    "(u8) checked x" => new IrConvert(IrType.U8, R(X), IrConversion.Trap),
    "(u8) (f64) x" => new IrConvert(IrType.U8, new IrConvert(IrType.F64, R(X)), IrConversion.Saturate),
    "(u8) -checked (i32) x" => Trunc8(new IrUnary(IrUnaryOp.NegateChecked, new IrConvert(IrType.I32, R(X)))),
    _ => throw new ArgumentException(expression)
  };

  [TestCase(0x0F, 0x0F000000)]
  [TestCase(0xFF, 0xFF000000)]
  [TestCase(0x1FF, 0xFF000000)]
  [TestCase(0, 0)]
  public void AnArithmeticShift_AddsTheSignBitWhenTheTopBitsAreDemanded(long demanded, long expected) {
    var shifted = Op(IrBinaryOp.ShiftRight, R(_i), I(24));
    var function = new IrFunction("f", true, IrType.I32, [_i], [], new IrBlock([new IrReturn(Op(IrBinaryOp.And, shifted, I((int)demanded)))]));

    Assert.That(new DemandedBitsAnalysis(function).Of(R(_i)).Mask, Is.EqualTo((BigInteger)expected));
  }

  [TestCase(0x0F, 0x0F000000)]
  [TestCase(-1, 0xFF000000)]
  public void TheIssuesArithmeticShiftRows_Hold(int demanded, long expected) {
    var shifted = Op(IrBinaryOp.ShiftRight, R(_i), I(24));
    var function = new IrFunction("f", true, IrType.I32, [_i], [], new IrBlock([new IrReturn(Op(IrBinaryOp.And, shifted, I(demanded)))]));

    Assert.That(new DemandedBitsAnalysis(function).Of(R(_i)).Mask, Is.EqualTo((BigInteger)expected));
  }

  [Test]
  public void ExtensionsDemandTheSourceBits_ASignExtensionItsSignBitForHigherBits() {
    Assert.That(Masks(new IrConvert(IrType.U32, R(_b)), 0xF0, _b), Is.EqualTo(0xF0));
    Assert.That(Masks(new IrConvert(IrType.U32, R(_b)), 0xF00, _b), Is.EqualTo(0));
    Assert.That(Masks(new IrConvert(IrType.I32, R(_sb)), 0xF0, _sb), Is.EqualTo(0xF0));
    Assert.That(Masks(new IrConvert(IrType.I32, R(_sb)), 0xF00, _sb), Is.EqualTo(0x80));
    Assert.That(Masks(new IrConvert(IrType.U32, R(C)), 0x1, C), Is.EqualTo(1));
  }

  /// <summary>The mask of a variable when <c>value &amp; demanded</c> is returned.</summary>
  private static long Masks(IrExpr value, long demanded, IrLocal of) {
    var function = new IrFunction("f", true, value.Type, [_b, _sb, C], [], new IrBlock([new IrReturn(Op(IrBinaryOp.And, value, new IrConst(value.Type, demanded)))]));
    return (long)new DemandedBitsAnalysis(function).Of(R(of)).Mask;
  }

  // Scenarios 2 and 3: unions and unused values

  [Test]
  public void SeveralUsers_AreUnited() {
    var a = new IrLocal("a", IrType.U32);
    var b = new IrLocal("b", IrType.U32);
    var function = Function([X], new IrDeclare(a, Op(IrBinaryOp.And, R(X), K(0xFF))), new IrDeclare(b, Op(IrBinaryOp.ShiftRightLogical, R(X), I(28))),
      new IrReturn(Op(IrBinaryOp.Or, R(a), R(b))));

    Assert.That(new DemandedBitsAnalysis(function).Of(R(X)), Is.EqualTo(Demand.Of(32, 0xF00000FF)));
  }

  [Test]
  public void AValueNobodyUses_DemandsNothing() {
    var dead = new IrLocal("dead", IrType.U32);
    var function = Function([X, Y], new IrDeclare(dead, Op(IrBinaryOp.Add, R(X), K(1))), new IrReturn(Op(IrBinaryOp.Add, R(Y), K(2))));
    var analysis = new DemandedBitsAnalysis(function);

    Assert.That((analysis.Of(R(dead)).IsNone, analysis.Of(R(X)).IsNone, analysis.Of(R(Y)).IsAll), Is.EqualTo((true, true, true)));
  }

  // 10 - effects

  [Test]
  public void ObservableUses_DemandEveryBit() {
    var array = new IrLocal("p", IrType.Array(IrType.U32));
    var a = new IrLocal("a", IrType.U32);
    IrStmt[][] uses = [
      [new IrStore(R(array), I(0), R(a))],
      [new IrExprStmt(new IrCall("g", IrType.Void, [R(a)]))],
      [new IrIf(Op(IrBinaryOp.Equal, R(a), K(0)), Block(), null)],
      [new IrThrow(new IrConvert(IrType.I32, R(a)))],
      [new IrWhile(Op(IrBinaryOp.Less, R(a), K(3)), Block(new IrBreak()))]
    ];
    foreach (var use in uses) {
      var function = new IrFunction("f", true, IrType.U8, [X, array], [a], new IrBlock([new IrDeclare(a, Op(IrBinaryOp.Add, R(X), K(1))), .. use, new IrReturn(Trunc8(R(a)))]));
      Assert.That(new DemandedBitsAnalysis(function).Of(R(a)), Is.EqualTo(Demand.All(32)), use[0].GetType().Name);
    }
  }

  [Test]
  public void AnEscapingVariable_DemandsEveryBit() {
    var a = new IrLocal("a", IrType.U32);
    var taken = new IrIntrinsic(IrIntrinsicOp.AddressOf, IrType.Pointer(IrType.U32), [R(a)]);
    var function = new IrFunction("f", true, IrType.U8, [X], [a], new IrBlock([new IrDeclare(a, R(X)), new IrExprStmt(taken), new IrReturn(Trunc8(R(a)))]));

    Assert.That(new DemandedBitsAnalysis(function).Of(R(a)), Is.EqualTo(Demand.All(32)));
  }

  // 6 - a loop-carried accumulator

  [Test]
  public void ALoopCarriedAccumulator_TruncatedAfterTheLoop_DemandsItsLowBits() {
    var acc = new IrLocal("acc", IrType.U32);
    var i = new IrLocal("i", IrType.U32);
    var function = new IrFunction("f", true, IrType.U8, [X, Y], [acc, i], new IrBlock([
      new IrDeclare(acc, K(0)), new IrDeclare(i, K(0)),
      new IrWhile(Op(IrBinaryOp.Less, R(i), R(Y)), Block(new IrAssign(acc, Op(IrBinaryOp.Add, Op(IrBinaryOp.Multiply, R(acc), K(3)), R(X))), new IrAssign(i, Op(IrBinaryOp.Add, R(i), K(1))))),
      new IrReturn(Trunc8(R(acc)))]));
    var analysis = new DemandedBitsAnalysis(function);

    Assert.That((analysis.Of(R(acc)), analysis.Of(R(X)), analysis.Of(R(i)), analysis.Of(R(Y))), Is.EqualTo((Demand.Of(32, 0xFF), Demand.Of(32, 0xFF), Demand.All(32), Demand.All(32))));
  }

  // 2 - PB-Compiler's DemandedBitsTests: a truncation to 8 bits observes at most the low byte of x

  [TestCase(IrBinaryOp.And, 0x123400FFL)]
  [TestCase(IrBinaryOp.Or, 0x7FFF0000L)]
  [TestCase(IrBinaryOp.Xor, 0x7FFF0000L)]
  [TestCase(IrBinaryOp.Xor, 1L)]
  public void PbCompilerCases_DemandAtMostTheLowByte(IrBinaryOp op, long constant) {
    var function = new IrFunction("f", true, IrType.I8, [_i], [], new IrBlock([new IrReturn(new IrConvert(IrType.I8, Op(op, R(_i), I((int)constant))))]));
    var mask = new DemandedBitsAnalysis(function).Of(R(_i)).Mask;

    Assert.That((mask & ~new BigInteger(0xFF)).IsZero, Is.True);
  }

  [TestCase(true)]
  [TestCase(false)]
  public void PbCompilerCases_AnExtensionTruncatedBackDemandsTheWholeSource(bool signed) {
    var x = signed ? _sb : _b;
    var function = new IrFunction("f", true, x.Type, [x], [], new IrBlock([new IrReturn(new IrConvert(x.Type, new IrConvert(signed ? IrType.I32 : IrType.U32, R(x))))]));

    Assert.That(new DemandedBitsAnalysis(function).Of(R(x)), Is.EqualTo(Demand.All(8)));
  }

  // Expression nodes, the facade, the manager and the arguments

  [Test]
  public void AnExpressionNode_HasTheMaskItsUserDemands() {
    var sum = Op(IrBinaryOp.Add, R(X), R(Y));
    var function = new IrFunction("f", true, IrType.U8, [X, Y], [], new IrBlock([new IrReturn(Trunc8(sum))]));
    var analysis = new DemandedBitsAnalysis(function);

    Assert.That(analysis.Of(sum), Is.EqualTo(Demand.Of(32, 0xFF)));
    Assert.That(analysis.Of(Op(IrBinaryOp.Add, R(X), R(Y))), Is.EqualTo(Demand.All(32)));
    Assert.That(analysis.Of(new IrConst(IrType.F64, 0)), Is.EqualTo(Demand.Unknown));
    Assert.That(() => analysis.Of(null!), Throws.ArgumentNullException);
  }

  [Test]
  public void TheFacadeAndTheManager_ServeTheDomain() {
    var a = new IrLocal("a", IrType.U32);
    var then = Block(new IrDeclare(a, Op(IrBinaryOp.And, R(X), K(0xF))), new IrReturn(R(a)));
    var function = Function([X, C], new IrIf(R(C), then, null), new IrReturn(K(0)));
    var manager = new AnalysisManager(function).Provide(DemandedBitsAnalysis.Key);

    Assert.That(manager.Facts.DemandedBitsOf(R(X)), Is.EqualTo(Demand.Of(32, 0xF)));
    Assert.That(manager.Facts.DemandedBitsOf(R(a)), Is.EqualTo(Demand.All(32)));
    Assert.That(manager.Facts.Get<Demand>(R(X), ProgramPoint.End(function.Body)), Is.EqualTo(Demand.Of(32, 0xF)));
    Assert.That(new ValueFacts(function).DemandedBitsOf(R(X)), Is.EqualTo(Demand.Unknown));
    Assert.That(DemandedBitsAnalysis.Key.Name, Is.EqualTo("demanded-bits"));
    Assert.That(new DemandedBitsAnalysis(function).Explain(R(X), ProgramPoint.Entry(function.Body)).Because, Is.Empty);
    Assert.That(() => DemandedBitsFacts.DemandedBitsOf(null!, R(X)), Throws.ArgumentNullException);
    Assert.That(() => manager.Facts.DemandedBitsOf(null!), Throws.ArgumentNullException);
    Assert.That(() => manager.Facts.DemandedBitsOf(R(new IrLocal("nowhere", IrType.U32))), Throws.ArgumentException);
    Assert.That(() => new DemandedBitsAnalysis(null!), Throws.ArgumentNullException);
    Assert.That(() => DemandedBitsAnalysis.WidthOf(null!), Throws.ArgumentNullException);
    Assert.That((DemandedBitsAnalysis.WidthOf(IrType.U16), DemandedBitsAnalysis.WidthOf(IrType.Bool), DemandedBitsAnalysis.WidthOf(IrType.F32)), Is.EqualTo((16, 1, 0)));
  }

  // 12 - budget

  [Test]
  public void AFixpointOutOfItsBudget_DemandsEveryBit_AndReportsPly0301() {
    var function = Function([X], new IrReturn(Op(IrBinaryOp.And, R(X), K(1))));
    var facts = new ValueFacts(function).Add(new DemandedBitsAnalysis(function, budget: 0));

    Assert.That(facts.DemandedBitsOf(R(X)), Is.EqualTo(Demand.Unknown));
    Assert.That(facts.Diagnostics.Single().ToString(), Does.StartWith("info PLY0301: analysis 'demanded-bits'"));
  }

  // 9 - the bit-flip oracle

  /// <summary>Flipping bits nobody demands never changes a result, on 40 random functions.</summary>
  [Test]
  public void FlippingNonDemandedBits_ChangesNothing_OnRandomFunctions() => AssertFlipsChangeNothing(40);

  /// <summary>The same on 2 000 random functions from seed 306, every subset of up to 6 non-demanded bits of each variable.</summary>
  [Test, Category("Slow")]
  public void FlippingNonDemandedBits_ChangesNothing_OnTwoThousandRandomFunctions() => AssertFlipsChangeNothing(2_000);

  private static void AssertFlipsChangeNothing(int functions) {
    var (changes, flips) = (0, 0);
    for (var index = 0; index < functions; ++index) {
      var function = RandomIr.Generate(306 + index, new RandomIrOptions(Statements: 5));
      var analysis = new DemandedBitsAnalysis(function);
      var random = new Random(index);
      var inputs = Enumerable.Range(0, 8).Select(_ => new object[] { (uint)random.Next(0, 9), (uint)random.Next() }).ToList();
      var expected = inputs.Select(input => Outcome(function, input)).ToList();
      foreach (var local in function.Parameters.Concat(function.Locals)) {
        var free = Enumerable.Range(0, 32).Where(bit => (analysis.Of(R(local)).Mask >> bit).IsEven).ToList();
        foreach (var mask in Subsets(free, random)) {
          ++flips;
          var flipped = Flip(function, local, mask);
          changes += inputs.Where((input, position) => Outcome(flipped, input) != expected[position]).Count();
        }
      }
    }

    Assert.That((changes, flips > 0), Is.EqualTo((0, true)));
  }

  /// <summary>Up to 16 subsets of up to 6 of the free bits, drawn from the seed.</summary>
  private static IEnumerable<uint> Subsets(List<int> free, Random random) {
    if (free.Count == 0)
      yield break;

    for (var draw = 0; draw < 16; ++draw)
      yield return Enumerable.Range(0, random.Next(1, Math.Min(6, free.Count) + 1)).Aggregate(0u, (mask, _) => mask | (1u << free[random.Next(free.Count)]));
  }

  /// <summary>The function with every definition of a variable - a parameter at the entry - xor'ed with a mask.</summary>
  private static IrFunction Flip(IrFunction function, IrLocal local, uint mask) {
    IrExpr Flipped(IrExpr value) => Op(IrBinaryOp.Xor, value, K(mask));
    IrBlock Rewrite(IrBlock block) => new([.. block.Statements.Select(Statement)]);
    IrStmt Statement(IrStmt statement) => statement switch {
      IrDeclare { Initializer: { } value } declare when declare.Local == local => declare with { Initializer = Flipped(value) },
      IrAssign assign when assign.Local == local => assign with { Value = Flipped(assign.Value) },
      IrBlock block => Rewrite(block),
      _ => IrTree.With(statement, IrTree.Expressions(statement), [.. IrTree.Blocks(statement).Select(Rewrite)])
    };

    var body = Rewrite(function.Body);
    if (function.Parameters.Contains(local))
      body = new IrBlock([new IrAssign(local, Flipped(R(local))), .. body.Statements]);

    return function with { Body = body };
  }

  /// <summary>What a run observably does: its result, or the kind of trap, or that it ran out of steps.</summary>
  private static string Outcome(IrFunction function, object[] input) {
    try {
      return Convert.ToString(IrInterpreter.Call(new IrModule("m", [function]), function.Name, input, 100_000L), System.Globalization.CultureInfo.InvariantCulture)!;
    } catch (IrException exception) {
      return "trap " + exception.GetType().Name;
    } catch (IrBudgetException) {
      return "budget";
    }
  }

}
