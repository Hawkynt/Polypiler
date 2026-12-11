using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Checking;
using Polypiler.Core.Analysis.Congruence;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.IR;
using static Polypiler.Tests.Analysis.AnalysisIr;
using Fact = Polypiler.Core.Analysis.Congruence.Congruence;

namespace Polypiler.Tests.Analysis;

/// <summary>The congruence analysis (#84): facts of expressions, the wrapping rule, loops, edges, decided equalities and soundness under execution.</summary>
[TestFixture]
public sealed class CongruenceAnalysisTests {

  private static readonly IrLocal _i = new("i", IrType.I32);
  private static readonly IrLocal _len = new("len", IrType.U32);

  private static IrExpr I(int value) => new IrConst(IrType.I32, value);

  private static IrExpr Eq(IrExpr left, IrExpr right) => Op(IrBinaryOp.Equal, left, right);

  /// <summary>The analysis of a function over <c>x, y: u32</c>, <c>i: i32</c> and <c>c: bool</c> whose body is the statements and a return.</summary>
  private static (CongruenceAnalysis Analysis, IrFunction Function) Analysed(params IrStmt[] body) {
    var function = Function([X, Y, _i, C], [.. body, new IrReturn(K(0))]);
    return (new CongruenceAnalysis(function), function);
  }

  /// <summary>The fact of an expression at the entry of the body.</summary>
  private static Fact FactOf(IrExpr expression) {
    var (analysis, function) = Analysed();
    return analysis.At(expression, ProgramPoint.Entry(function.Body));
  }

  private static IrExpr Times(IrExpr value, long factor) => Op(IrBinaryOp.Multiply, value, K(factor));

  // 1, 3, 5, 6, 10 - expressions

  [TestCase("x * 8", 8, 0)]
  [TestCase("x * 8 + 2", 8, 2)]
  [TestCase("x << 3", 8, 0)]
  [TestCase("x << 35", 8, 0)]
  [TestCase("x * 12", 4, 0)]
  [TestCase("(x & 127) * 12", 12, 0)]
  [TestCase("(x & 127) * 12 + 12", 12, 0)]
  [TestCase("(x & 127) * 12 - 12", 4, 0)]
  [TestCase("(x & 127) * 12 + 24 - 12", 12, 0)]
  [TestCase("(x & 127) << 2", 4, 0)]
  [TestCase("(x & 7) * 3 *checked 4", 12, 0)]
  [TestCase("x * 6 - 4", 2, 0)]
  [TestCase("x & 0xFFFFFFF8", 8, 0)]
  [TestCase("8 & x", 8, 0)]
  [TestCase("x * 0", 0, 0)]
  [TestCase("i * 8", 8, 0)]
  [TestCase("(i & 127) * 12", 12, 0)]
  [TestCase("(i64) (i * 8)", 8, 0)]
  [TestCase("(i64) ((i & 127) * 12)", 12, 0)]
  [TestCase("(i64) -8", 0, -8)]
  [TestCase("(i64) 8", 0, 8)]
  [TestCase("(u64) (x * 8)", 8, 0)]
  [TestCase("(i32) (x * 8)", 8, 0)]
  [TestCase("(u8) (x * 768)", 0, 0)]
  [TestCase("(x * 8 + 6) % 4", 0, 2)]
  [TestCase("c ? x * 8 : x * 4 + 4", 4, 0)]
  [TestCase("x * 8 == 3 ? 5 : 7", 0, 7)]
  [TestCase("x * 8 == 0 ? 5 : 7", 2, 1)]
  [TestCase("x * 8 != 3 ? 5 : 7", 0, 5)]
  public void Expressions_HaveTheirCongruence(string expression, long modulus, long residue) {
    var fact = FactOf(Parse(expression));
    var expected = modulus == 0 ? Fact.Constant(residue < 0 ? (System.Numerics.BigInteger.One << 64) + residue : residue) : Fact.Of(modulus, residue);
    Assert.That(fact, Is.EqualTo(expected), expression);
  }

  [TestCase("x + y")]
  [TestCase("x % 4")]
  [TestCase("(x * 8 + 6) % 3")]
  [TestCase("x % 0")]
  [TestCase("i % 4")]
  [TestCase("x / 2")]
  [TestCase("x << y")]
  [TestCase("x & y")]
  [TestCase("x ^ 8")]
  [TestCase("x * 3")]
  [TestCase("(i64) (i * 3)")]
  [TestCase("(u32) c")]
  [TestCase("call")]
  [TestCase("x == 1")]
  [TestCase("2.5")]
  public void OtherExpressions_AreUnknown(string expression) => Assert.That(FactOf(Parse(expression)).IsUnknown, Is.True, expression);

  private static IrExpr Parse(string expression) => expression switch {
    "x * 8" => Times(R(X), 8),
    "x * 8 + 2" => Op(IrBinaryOp.Add, Times(R(X), 8), K(2)),
    "x << 3" => Op(IrBinaryOp.ShiftLeft, R(X), I(3)),
    "x << 35" => Op(IrBinaryOp.ShiftLeft, R(X), I(35)),
    "x * 12" => Times(R(X), 12),
    "(x & 127) * 12" => Times(Op(IrBinaryOp.And, R(X), K(127)), 12),
    "(x & 127) * 12 + 12" => Op(IrBinaryOp.Add, Times(Op(IrBinaryOp.And, R(X), K(127)), 12), K(12)),
    "(x & 127) * 12 - 12" => Op(IrBinaryOp.Subtract, Times(Op(IrBinaryOp.And, R(X), K(127)), 12), K(12)),
    "(x & 127) * 12 + 24 - 12" => Op(IrBinaryOp.Subtract, Op(IrBinaryOp.Add, Times(Op(IrBinaryOp.And, R(X), K(127)), 12), K(24)), K(12)),
    "(x & 127) << 2" => Op(IrBinaryOp.ShiftLeft, Op(IrBinaryOp.And, R(X), K(127)), I(2)),
    "(x & 7) * 3 *checked 4" => Op(IrBinaryOp.MultiplyChecked, Times(Op(IrBinaryOp.And, R(X), K(7)), 3), K(4)),
    "x * 6 - 4" => Op(IrBinaryOp.Subtract, Times(R(X), 6), K(4)),
    "x & 0xFFFFFFF8" => Op(IrBinaryOp.And, R(X), K(0xFFFFFFF8)),
    "8 & x" => Op(IrBinaryOp.And, K(8), R(X)),
    "x * 0" => Times(R(X), 0),
    "i * 8" => Op(IrBinaryOp.Multiply, R(_i), I(8)),
    "(i & 127) * 12" => Op(IrBinaryOp.Multiply, Op(IrBinaryOp.And, R(_i), I(127)), I(12)),
    "(i64) (i * 8)" => new IrConvert(IrType.I64, Op(IrBinaryOp.Multiply, R(_i), I(8))),
    "(i64) ((i & 127) * 12)" => new IrConvert(IrType.I64, Op(IrBinaryOp.Multiply, Op(IrBinaryOp.And, R(_i), I(127)), I(12))),
    "(i64) -8" => new IrConvert(IrType.I64, I(-8)),
    "(i64) 8" => new IrConvert(IrType.I64, I(8)),
    "(u64) (x * 8)" => new IrConvert(IrType.U64, Times(R(X), 8)),
    "(i32) (x * 8)" => new IrConvert(IrType.I32, Times(R(X), 8)),
    "(u8) (x * 768)" => new IrConvert(IrType.U8, Times(R(X), 768)),
    "(x * 8 + 6) % 4" => Op(IrBinaryOp.Remainder, Op(IrBinaryOp.Add, Times(R(X), 8), K(6)), K(4)),
    "c ? x * 8 : x * 4 + 4" => new IrConditional(R(C), Times(R(X), 8), Op(IrBinaryOp.Add, Times(R(X), 4), K(4))),
    "x * 8 == 3 ? 5 : 7" => new IrConditional(Eq(Times(R(X), 8), K(3)), K(5), K(7)),
    "x * 8 == 0 ? 5 : 7" => new IrConditional(Eq(Times(R(X), 8), K(0)), K(5), K(7)),
    "x * 8 != 3 ? 5 : 7" => new IrConditional(Op(IrBinaryOp.NotEqual, Times(R(X), 8), K(3)), K(5), K(7)),
    "x + y" => Op(IrBinaryOp.Add, R(X), R(Y)),
    "x % 4" => Op(IrBinaryOp.Remainder, R(X), K(4)),
    "(x * 8 + 6) % 3" => Op(IrBinaryOp.Remainder, Op(IrBinaryOp.Add, Times(R(X), 8), K(6)), K(3)),
    "x % 0" => Op(IrBinaryOp.Remainder, R(X), K(0)),
    "i % 4" => Op(IrBinaryOp.Remainder, R(_i), I(4)),
    "x / 2" => Op(IrBinaryOp.Divide, R(X), K(2)),
    "x << y" => Op(IrBinaryOp.ShiftLeft, R(X), new IrConvert(IrType.I32, R(Y))),
    "x & y" => Op(IrBinaryOp.And, R(X), R(Y)),
    "x ^ 8" => Op(IrBinaryOp.Xor, R(X), K(8)),
    "x * 3" => Times(R(X), 3),
    "(i64) (i * 3)" => new IrConvert(IrType.I64, Op(IrBinaryOp.Multiply, R(_i), I(3))),
    "(u32) c" => new IrConvert(IrType.U32, R(C)),
    "call" => new IrCall("g", IrType.U32, []),
    "x == 1" => Eq(R(X), K(1)),
    "2.5" => new IrConst(IrType.F64, 0),
    _ => throw new ArgumentException(expression)
  };

  // 2 - a loop with step 4

  [Test]
  public void ALoopCounterWithStepFour_IsAMultipleOfFour() {
    var i = new IrLocal("i", IrType.U32);
    var body = Block(new IrAssign(i, Op(IrBinaryOp.Add, R(i), K(4))));
    var function = Function([_len], new IrDeclare(i, K(0)), new IrWhile(Op(IrBinaryOp.Less, R(i), R(_len)), body), new IrReturn(R(i)));
    var analysis = new CongruenceAnalysis(function);

    Assert.That(analysis.At(R(i), new ProgramPoint(function.Body, 2)), Is.EqualTo(Fact.Of(4, 0)));
    Assert.That(analysis.At(R(i), ProgramPoint.Entry(body)), Is.EqualTo(Fact.Of(4, 0)));
    Assert.That(analysis.At(R(i), ProgramPoint.End(body)), Is.EqualTo(Fact.Of(4, 0)));
  }

  [Test]
  public void ALoopThatStepsByThreeAndFive_KnowsNothing() {
    var i = new IrLocal("i", IrType.U32);
    var body = Block(new IrIf(R(C), Block(new IrAssign(i, Op(IrBinaryOp.Add, R(i), K(3)))), Block(new IrAssign(i, Op(IrBinaryOp.Add, R(i), K(5))))));
    var function = Function([_len, C], new IrDeclare(i, K(1)), new IrWhile(Op(IrBinaryOp.Less, R(i), R(_len)), body), new IrReturn(R(i)));

    Assert.That(new CongruenceAnalysis(function).At(R(i), new ProgramPoint(function.Body, 2)).IsUnknown, Is.True);
  }

  // 9 - refinement on edges

  [TestCase("x % 6 == 1", 6, 1, true)]
  [TestCase("1 == x % 6", 6, 1, true)]
  [TestCase("(x & 7) == 5", 8, 5, true)]
  [TestCase("(7 & x) == 5", 8, 5, true)]
  [TestCase("(x & 7) != 5", 8, 5, false)]
  [TestCase("!((x & 7) == 5)", 8, 5, false)]
  [TestCase("x % 6 == 1 && (x & 1) == 1", 6, 1, true)]
  [TestCase("x % 6 != 1 || (x & 1) != 1", 6, 1, false)]
  public void AResidueTest_RefinesTheVariableOnItsEdge(string condition, long modulus, long residue, bool onTheThenEdge) {
    var then = Block();
    var otherwise = Block();
    var function = Function([X, _i], new IrIf(ParseCondition(condition), then, otherwise), new IrReturn(K(0)));
    var analysis = new CongruenceAnalysis(function);
    var (refined, other) = onTheThenEdge ? (then, otherwise) : (otherwise, then);

    Assert.That(analysis.At(R(X), ProgramPoint.Entry(refined)), Is.EqualTo(Fact.Of(modulus, residue)), condition);
    Assert.That(analysis.At(R(X), ProgramPoint.Entry(other)).IsUnknown, Is.True, condition);
  }

  [TestCase("x % 6 == 7")]
  [TestCase("(x & 7) == 9")]
  [TestCase("x % 6 == 1 && (x & 3) == 2")]
  public void AnImpossibleResidueTest_MakesTheVariableUnreachableOnItsTrueEdge(string condition) {
    var then = Block();
    var function = Function([X, _i], new IrIf(ParseCondition(condition), then, null), new IrReturn(K(0)));

    Assert.That(new CongruenceAnalysis(function).At(R(X), ProgramPoint.Entry(then)).IsUnreachable, Is.True);
  }

  [TestCase("x < 5")]
  [TestCase("x % y == 1")]
  [TestCase("(x & 6) == 2")]
  [TestCase("(x & 0) == 0")]
  [TestCase("x % 6 == y")]
  [TestCase("i % 6 == 1")]
  [TestCase("x == 3")]
  [TestCase("(x & 7) == 5 || x == 1")]
  [TestCase("c")]
  public void AConditionItCannotUse_LeavesTheStateAlone(string condition) {
    var then = Block();
    var function = Function([X, Y, _i, C], new IrIf(ParseCondition(condition), then, null), new IrReturn(K(0)));
    var analysis = new CongruenceAnalysis(function);

    Assert.That((analysis.At(R(X), ProgramPoint.Entry(then)).IsUnknown, analysis.At(R(_i), ProgramPoint.Entry(then)).IsUnknown), Is.EqualTo((true, true)), condition);
  }

  private static IrExpr ParseCondition(string condition) => condition switch {
    "x % 6 == 1" => Eq(Op(IrBinaryOp.Remainder, R(X), K(6)), K(1)),
    "1 == x % 6" => Eq(K(1), Op(IrBinaryOp.Remainder, R(X), K(6))),
    "(x & 7) == 5" => Eq(Op(IrBinaryOp.And, R(X), K(7)), K(5)),
    "(7 & x) == 5" => Eq(Op(IrBinaryOp.And, K(7), R(X)), K(5)),
    "(x & 7) != 5" => Op(IrBinaryOp.NotEqual, Op(IrBinaryOp.And, R(X), K(7)), K(5)),
    "!((x & 7) == 5)" => new IrUnary(IrUnaryOp.LogicalNot, Eq(Op(IrBinaryOp.And, R(X), K(7)), K(5))),
    "x % 6 == 1 && (x & 1) == 1" => Op(IrBinaryOp.LogicalAnd, ParseCondition("x % 6 == 1"), Eq(Op(IrBinaryOp.And, R(X), K(1)), K(1))),
    "x % 6 != 1 || (x & 1) != 1" => Op(IrBinaryOp.LogicalOr, Op(IrBinaryOp.NotEqual, Op(IrBinaryOp.Remainder, R(X), K(6)), K(1)), Op(IrBinaryOp.NotEqual, Op(IrBinaryOp.And, R(X), K(1)), K(1))),
    "x % 6 == 7" => Eq(Op(IrBinaryOp.Remainder, R(X), K(6)), K(7)),
    "(x & 7) == 9" => Eq(Op(IrBinaryOp.And, R(X), K(7)), K(9)),
    "x % 6 == 1 && (x & 3) == 2" => Op(IrBinaryOp.LogicalAnd, ParseCondition("x % 6 == 1"), Eq(Op(IrBinaryOp.And, R(X), K(3)), K(2))),
    "x < 5" => Op(IrBinaryOp.Less, R(X), K(5)),
    "x % y == 1" => Eq(Op(IrBinaryOp.Remainder, R(X), R(Y)), K(1)),
    "(x & 6) == 2" => Eq(Op(IrBinaryOp.And, R(X), K(6)), K(2)),
    "(x & 0) == 0" => Eq(Op(IrBinaryOp.And, R(X), K(0)), K(0)),
    "x % 6 == y" => Eq(Op(IrBinaryOp.Remainder, R(X), K(6)), R(Y)),
    "i % 6 == 1" => Eq(Op(IrBinaryOp.Remainder, R(_i), I(6)), I(1)),
    "x == 3" => Eq(R(X), K(3)),
    "(x & 7) == 5 || x == 1" => Op(IrBinaryOp.LogicalOr, Eq(Op(IrBinaryOp.And, R(X), K(7)), K(5)), Eq(R(X), K(1))),
    "c" => R(C),
    _ => throw new ArgumentException(condition)
  };

  // Deciding

  [Test]
  public void AResidueTest_IsDecided() {
    var (analysis, function) = Analysed();
    var entry = ProgramPoint.Entry(function.Body);
    var b = Op(IrBinaryOp.Add, Times(R(X), 8), K(2));
    Truth Decide(IrExpr comparison) => analysis.Decide(comparison, entry);

    Assert.That((Decide(Eq(b, K(5))), Decide(Eq(b, K(10)))), Is.EqualTo((Truth.False, Truth.Unknown)));
    Assert.That((Decide(Op(IrBinaryOp.NotEqual, b, K(5))), Decide(Op(IrBinaryOp.NotEqual, b, K(10)))), Is.EqualTo((Truth.True, Truth.Unknown)));
    Assert.That(Decide(Eq(Times(R(X), 8), Op(IrBinaryOp.Add, Times(R(X), 4), K(2)))), Is.EqualTo(Truth.False));
    Assert.That((Decide(Eq(K(5), K(5))), Decide(Eq(K(5), K(6)))), Is.EqualTo((Truth.True, Truth.False)));
    Assert.That(Decide(Eq(Times(R(X), 8), Times(R(Y), 4))), Is.EqualTo(Truth.Unknown));
    Assert.That(Decide(Op(IrBinaryOp.LogicalAnd, R(C), Eq(b, K(5)))), Is.EqualTo(Truth.False));
    Assert.That(Decide(Op(IrBinaryOp.LogicalOr, R(C), Op(IrBinaryOp.NotEqual, b, K(5)))), Is.EqualTo(Truth.True));
    Assert.That(Decide(Op(IrBinaryOp.LogicalOr, Eq(b, K(5)), Eq(b, K(3)))), Is.EqualTo(Truth.False));
    Assert.That(Decide(Op(IrBinaryOp.LogicalAnd, R(C), Eq(b, K(10)))), Is.EqualTo(Truth.Unknown));
    Assert.That(Decide(new IrUnary(IrUnaryOp.LogicalNot, Eq(b, K(5)))), Is.EqualTo(Truth.True));
    Assert.That((Decide(Op(IrBinaryOp.Less, b, K(1))), Decide(R(C))), Is.EqualTo((Truth.Unknown, Truth.Unknown)));
    Assert.That(Decide(Op(IrBinaryOp.Equal, new IrConst(IrType.F64, 0), new IrConst(IrType.F64, 0))), Is.EqualTo(Truth.Unknown));
  }

  [Test]
  public void APointNoExecutionReaches_DecidesNothing_AndIsUnreachable() {
    var then = Block();
    var function = Function([X], new IrIf(Eq(Times(R(X), 8), K(3)), then, null), new IrReturn(K(0)));
    var analysis = new CongruenceAnalysis(function);

    Assert.That(analysis.Decide(Eq(R(X), K(1)), ProgramPoint.Entry(then)), Is.EqualTo(Truth.Unknown));
    Assert.That(analysis.At(R(X), ProgramPoint.Entry(then)).IsUnreachable, Is.True);
  }

  [Test]
  public void AnUnreachableOperand_DecidesNothing() {
    var then = Block();
    var function = Function([X], new IrIf(Eq(Op(IrBinaryOp.Remainder, R(X), K(6)), K(7)), then, null), new IrReturn(K(0)));
    var analysis = new CongruenceAnalysis(function);

    Assert.That(analysis.Decide(Eq(R(X), K(1)), ProgramPoint.Entry(then)), Is.EqualTo(Truth.Unknown));
    Assert.That(analysis.At(Op(IrBinaryOp.And, R(X), K(8)), ProgramPoint.Entry(then)).IsUnreachable, Is.True);
    Assert.That(analysis.At(Op(IrBinaryOp.And, K(8), R(X)), ProgramPoint.Entry(then)).IsUnreachable, Is.True);
  }

  // The facade, the manager, imports and the arguments

  [Test]
  public void TheFacadeAndTheManager_ServeTheDomain() {
    var a = new IrLocal("a", IrType.U32);
    var function = Function([X], new IrDeclare(a, Times(R(X), 8)), new IrReturn(K(0)));
    var point = new ProgramPoint(function.Body, 1);
    var manager = new AnalysisManager(function).Provide(CongruenceAnalysis.Key);

    Assert.That(manager.Facts.CongruenceAt(R(a), point), Is.EqualTo(Fact.Of(8, 0)));
    Assert.That(manager.Facts.Decide(Eq(R(a), K(5)), point), Is.EqualTo(Truth.False));
    Assert.That(new ValueFacts(function).CongruenceAt(R(a), point), Is.EqualTo(Fact.Unknown));
    Assert.That(CongruenceAnalysis.Key.Name, Is.EqualTo("congruence"));
    Assert.That(new CongruenceAnalysis(function).Explain(R(a), point).Because, Has.Count.EqualTo(1));
    Assert.That(() => CongruenceFacts.CongruenceAt(null!, R(a), point), Throws.ArgumentNullException);
    Assert.That(() => CongruenceAnalysis.WidthOf(null!), Throws.ArgumentNullException);
    Assert.That((CongruenceAnalysis.WidthOf(IrType.U8), CongruenceAnalysis.WidthOf(IrType.Bool), CongruenceAnalysis.WidthOf(IrType.F64)), Is.EqualTo((8, 0, 0)));
  }

  [Test]
  public void AnImportedCSharpMethod_IsAnalysed() {
    var function = Imported("public static byte F(byte x) { byte r = (byte)(x * 6); return r; }", "F");
    var facts = new ValueFacts(function).Add(new CongruenceAnalysis(function));
    var r = function.Locals.Single(local => local.Name == "r");

    Assert.That(facts.CongruenceAt(new IrLocalRef(r), new ProgramPoint(function.Body, function.Body.Statements.Count - 1)), Is.EqualTo(Fact.Of(2, 0)));
  }

  [Test]
  public void AWalkOutOfItsBudget_IsUnknownThroughTheFacade() {
    var function = Function([X], new IrDeclare(new IrLocal("a", IrType.U32), Times(R(X), 8)), new IrReturn(K(0)));
    var facts = new ValueFacts(function).Add(new CongruenceAnalysis(function, budget: 0));

    Assert.That(facts.CongruenceAt(R(X), ProgramPoint.Entry(function.Body)), Is.EqualTo(Fact.Unknown));
    Assert.That(facts.Diagnostics.Single().ToString(), Does.StartWith("info PLY0301: analysis 'congruence'"));
  }

  // 11 - soundness under execution

  /// <summary>Congruences hold on every run of 25 random functions, 16 inputs each.</summary>
  [Test]
  public void CongruencesAreSoundOnRandomFunctions() => AssertSound(25);

  /// <summary>Congruences hold on every run of 10 000 random functions from seed 304, 16 inputs each.</summary>
  [Test, Category("Slow")]
  public void CongruencesAreSoundOnTenThousandRandomFunctions() => AssertSound(10_000);

  private static void AssertSound(int functions) {
    var violations = 0;
    for (var index = 0; index < functions; ++index) {
      var function = RandomIr.Generate(304 + index);
      var facts = new ValueFacts(function).Add(new CongruenceAnalysis(function));
      var locals = function.Parameters.Concat(function.Locals).ToList();
      foreach (var block in Blocks(function))
        for (var statement = 0; statement <= block.Statements.Count; ++statement) {
          var point = new ProgramPoint(block, statement);
          foreach (var local in locals.Where(local => facts.Layout.Defined(local, point))) {
            facts.Get<Fact>(local, point);
            facts.Decide(Eq(R(local), K(index % 9)), point);
          }
        }

      var random = new Random(index);
      violations += FactChecker.Run(facts, [.. Enumerable.Range(0, 16).Select(_ => new object[] { (uint)random.Next(0, 9) * 4, (uint)random.Next() })]).Count;
    }

    Assert.That(violations, Is.Zero);
  }

}
