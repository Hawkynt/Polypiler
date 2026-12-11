using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.Analysis.Relational;
using Polypiler.Core.IR;
using static Polypiler.Tests.Analysis.AnalysisIr;

namespace Polypiler.Tests.Analysis;

/// <summary>The relational analysis (#349): constraints from guards and definitions, their closure, deciding and soundness under execution.</summary>
[TestFixture]
public sealed class RelationalAnalysisTests {

  private static readonly IrLocal _i = new("i", IrType.U32);
  private static readonly IrLocal _j = new("j", IrType.U32);
  private static readonly IrLocal _n = new("n", IrType.U32);
  private static readonly IrLocal _len = new("len", IrType.U32);
  private static readonly IrLocal _si = new("si", IrType.I32);
  private static readonly IrLocal _slen = new("slen", IrType.I32);

  private static IrExpr Cmp(IrBinaryOp op, IrExpr left, IrExpr right) => Op(op, left, right);

  private static IrExpr Lt(IrLocal left, IrLocal right) => Cmp(IrBinaryOp.Less, R(left), R(right));

  private static IrExpr Plus(IrLocal local, long c) => Op(IrBinaryOp.Add, R(local), new IrConst(local.Type, c));

  /// <summary>A function over the parameters whose body runs <paramref name="statements"/>, with a probe block <c>here</c> where a pass would ask.</summary>
  private static (RelationalAnalysis Analysis, ProgramPoint Here) At(IrLocal[] parameters, Func<IrBlock, IrStmt[]> statements) {
    var here = Block();
    var function = Function(parameters, [.. statements(here), new IrReturn(K(0))]);
    return (new RelationalAnalysis(function), ProgramPoint.Entry(here));
  }

  /// <summary>An if whose then block is the probe.</summary>
  private static IrStmt[] Guarded(IrExpr condition, IrBlock here, params IrStmt[] before) => [.. before, new IrIf(condition, here, null)];

  // 1 - the loop guard; 9 - not dominating

  [Test]
  public void ALoopGuard_ProvesTheIndexBelowTheLength_InTheBodyBeforeTheIndexChanges() {
    var probe = Block();
    var body = Block(new IrIf(R(C), probe, null), new IrAssign(_i, Plus(_i, 1)));
    var function = Function([_len, C], new IrDeclare(_i, K(0)), new IrWhile(Lt(_i, _len), body), new IrReturn(K(0)));
    var analysis = new RelationalAnalysis(function);

    Assert.That(analysis.Decide(Lt(_i, _len), ProgramPoint.Entry(body)), Is.EqualTo(Truth.True));
    Assert.That(analysis.Decide(Lt(_i, _len), ProgramPoint.Entry(probe)), Is.EqualTo(Truth.True));
    Assert.That(analysis.Decide(Lt(_i, _len), ProgramPoint.End(body)), Is.EqualTo(Truth.Unknown));
    Assert.That(analysis.Decide(Cmp(IrBinaryOp.GreaterOrEqual, R(_i), R(_len)), new ProgramPoint(function.Body, 2)), Is.EqualTo(Truth.True));
  }

  [Test]
  public void AGuardThatDoesNotDominate_IsNotUsed() {
    var join = new IrLocal("t", IrType.U32);
    var function = Function([_i, _len], new IrDeclare(join, K(0)), new IrIf(Lt(_i, _len), Block(new IrAssign(join, K(1))), Block(new IrAssign(join, K(2)))), new IrReturn(K(0)));

    Assert.That(new RelationalAnalysis(function).Decide(Lt(_i, _len), new ProgramPoint(function.Body, 2)), Is.EqualTo(Truth.Unknown));
  }

  [Test]
  public void TheFalseEdge_GivesTheMirroredConstraint() {
    var then = Block();
    var otherwise = Block();
    var function = Function([_i, _len], new IrIf(Lt(_i, _len), then, otherwise), new IrReturn(K(0)));
    var analysis = new RelationalAnalysis(function);

    Assert.That(analysis.Decide(Cmp(IrBinaryOp.LessOrEqual, R(_len), R(_i)), ProgramPoint.Entry(otherwise)), Is.EqualTo(Truth.True));
    Assert.That(analysis.Decide(Lt(_i, _len), ProgramPoint.Entry(otherwise)), Is.EqualTo(Truth.False));
    Assert.That(analysis.Decide(Lt(_i, _len), ProgramPoint.Entry(then)), Is.EqualTo(Truth.True));
  }

  // 3 - chains

  [Test]
  public void AChain_IsDecidedUpToTwoIntermediateValues() {
    IrLocal[] v = [.. "abcde".Select(name => new IrLocal(name.ToString(), IrType.U32))];
    var (analysis, here) = At(v, probe => [new IrIf(Op(IrBinaryOp.LogicalAnd, Op(IrBinaryOp.LogicalAnd, Lt(v[0], v[1]), Lt(v[1], v[2])), Op(IrBinaryOp.LogicalAnd, Lt(v[2], v[3]), Lt(v[3], v[4]))), probe, null)]);

    Assert.That(Enumerable.Range(1, 4).Select(index => analysis.Decide(Lt(v[0], v[index]), here)), Is.EqualTo(new[] { Truth.True, Truth.True, Truth.True, Truth.Unknown }));
    Assert.That(analysis.MaxDifference(R(v[0]), R(v[3]), Signedness.Unsigned, here), Is.EqualTo((BigInteger?)(-3)));
    Assert.That(analysis.MaxDifference(R(v[0]), R(v[4]), Signedness.Unsigned, here), Is.Null);
  }

  // 4 - 16 and 17 constraints on one value

  [Test]
  public void AValueKeepsSixteenConstraints_TheSeventeenthIsDropped() {
    IrLocal[] bounds = [.. Enumerable.Range(0, 17).Select(index => new IrLocal("b" + index, IrType.U32))];
    var condition = bounds.Select(bound => Lt(_i, bound)).Aggregate((left, right) => Op(IrBinaryOp.LogicalAnd, left, right));
    var (analysis, here) = At([_i, .. bounds], probe => [new IrIf(condition, probe, null)]);
    var closure = analysis.ConstraintsAt(here);

    Assert.That((closure.Count, closure.Dropped), Is.EqualTo((16, 1)));
    Assert.That(analysis.Decide(Lt(_i, bounds[15]), here), Is.EqualTo(Truth.True));
    Assert.That(analysis.Decide(Lt(_i, bounds[16]), here), Is.EqualTo(Truth.Unknown));
  }

  // 5, 8 - offsets

  [Test]
  public void OffByOneForms_NeedTheirOwnProof() {
    var (afterIndex, here) = At([_i, _len], probe => Guarded(Lt(_i, _len), probe));
    Assert.That(afterIndex.Decide(Cmp(IrBinaryOp.Less, Plus(_i, 1), R(_len)), here), Is.EqualTo(Truth.Unknown));
    Assert.That(afterIndex.Decide(Cmp(IrBinaryOp.LessOrEqual, Plus(_i, 1), R(_len)), here), Is.EqualTo(Truth.True));

    var (afterOffset, there) = At([_i, _len], probe => Guarded(Cmp(IrBinaryOp.Less, Plus(_i, 1), R(_len)), probe));
    Assert.That(afterOffset.Decide(Cmp(IrBinaryOp.Less, Plus(_i, 1), R(_len)), there), Is.EqualTo(Truth.True));
    Assert.That(afterOffset.Decide(Lt(_i, _len), there), Is.EqualTo(Truth.Unknown));
  }

  [Test]
  public void ADefinitionByAnOffset_RelatesWhereItCannotWrap() {
    var (offset, here) = At([_i, _len], probe => Guarded(Lt(_i, _len), probe, new IrDeclare(_j, K(0))));
    _ = offset;
    var function = Function([_i, _len], new IrIf(Lt(_i, _len), Block(new IrDeclare(_j, Plus(_i, 1)), new IrReturn(K(1))), null), new IrReturn(K(0)));
    var then = ((IrIf)function.Body.Statements[0]).Then;
    var analysis = new RelationalAnalysis(function);
    var point = new ProgramPoint(then, 1);

    Assert.That(analysis.MaxDifference(R(_j), R(_len), Signedness.Unsigned, point), Is.EqualTo((BigInteger?)0));
    Assert.That(analysis.MaxDifference(R(_j), R(_i), Signedness.Unsigned, point), Is.EqualTo((BigInteger?)1));
    Assert.That(analysis.MaxDifference(R(_i), R(_j), Signedness.Unsigned, point), Is.EqualTo((BigInteger?)(-1)));
    Assert.That(analysis.Decide(Lt(_j, _len), point), Is.EqualTo(Truth.Unknown));
    Assert.That(analysis.Decide(Cmp(IrBinaryOp.LessOrEqual, R(_j), R(_len)), point), Is.EqualTo(Truth.True));
  }

  [Test]
  public void APossiblyWrappingAddition_YieldsNoRelation() {
    var function = Function([_i], new IrDeclare(_j, Plus(_i, 1)), new IrReturn(R(_j)));
    var analysis = new RelationalAnalysis(function);
    var point = new ProgramPoint(function.Body, 1);

    Assert.That(analysis.MaxDifference(R(_j), R(_i), Signedness.Unsigned, point), Is.Null);
    Assert.That(analysis.MaxDifference(R(_j), Plus(_i, 1), Signedness.Unsigned, point), Is.EqualTo((BigInteger?)0));
  }

  [TestCase(true, -1)]
  [TestCase(false, null)]
  public void ASubtractionByAConstant_RelatesOnlyWithANoWrapProof(bool proven, int? expected) {
    var guard = Cmp(IrBinaryOp.GreaterOrEqual, R(_i), K(proven ? 1 : 0));
    var function = Function([_i], new IrIf(guard, Block(new IrDeclare(_j, Op(IrBinaryOp.Subtract, R(_i), K(1))), new IrReturn(K(1))), null), new IrReturn(K(0)));
    var then = ((IrIf)function.Body.Statements[0]).Then;

    Assert.That(new RelationalAnalysis(function).MaxDifference(R(_j), R(_i), Signedness.Unsigned, new ProgramPoint(then, 1)), Is.EqualTo((BigInteger?)expected));
  }

  [Test]
  public void ACheckedOffset_CannotWrap() {
    var function = Function([_i], new IrDeclare(_j, Op(IrBinaryOp.AddChecked, R(_i), K(2))), new IrReturn(R(_j)));

    Assert.That(new RelationalAnalysis(function).MaxDifference(R(_i), R(_j), Signedness.Unsigned, new ProgramPoint(function.Body, 1)), Is.EqualTo((BigInteger?)(-2)));
  }

  // 6 - at the type maximum

  [Test]
  public void AGuardAgainstTheTypeMaximum_StillHolds() {
    var max = new IrConst(IrType.U32, uint.MaxValue);
    var (analysis, here) = At([_i, _len], probe => Guarded(Op(IrBinaryOp.LogicalAnd, Cmp(IrBinaryOp.Equal, R(_len), max), Lt(_i, _len)), probe));

    Assert.That(analysis.Decide(Lt(_i, _len), here), Is.EqualTo(Truth.True));
    Assert.That(analysis.Decide(Cmp(IrBinaryOp.Less, Plus(_i, 1), R(_len)), here), Is.EqualTo(Truth.Unknown));
  }

  // 7 - every predicate, mirrored, in both views

  [TestCase(IrBinaryOp.Less, IrBinaryOp.Less, "True")]
  [TestCase(IrBinaryOp.Less, IrBinaryOp.LessOrEqual, "True")]
  [TestCase(IrBinaryOp.Less, IrBinaryOp.Greater, "False")]
  [TestCase(IrBinaryOp.Less, IrBinaryOp.GreaterOrEqual, "False")]
  [TestCase(IrBinaryOp.Less, IrBinaryOp.Equal, "False")]
  [TestCase(IrBinaryOp.Less, IrBinaryOp.NotEqual, "True")]
  [TestCase(IrBinaryOp.LessOrEqual, IrBinaryOp.Less, "Unknown")]
  [TestCase(IrBinaryOp.LessOrEqual, IrBinaryOp.LessOrEqual, "True")]
  [TestCase(IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, "False")]
  [TestCase(IrBinaryOp.LessOrEqual, IrBinaryOp.GreaterOrEqual, "Unknown")]
  [TestCase(IrBinaryOp.Greater, IrBinaryOp.Greater, "True")]
  [TestCase(IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual, "True")]
  [TestCase(IrBinaryOp.Greater, IrBinaryOp.LessOrEqual, "False")]
  [TestCase(IrBinaryOp.GreaterOrEqual, IrBinaryOp.GreaterOrEqual, "True")]
  [TestCase(IrBinaryOp.GreaterOrEqual, IrBinaryOp.Less, "False")]
  [TestCase(IrBinaryOp.Equal, IrBinaryOp.Equal, "True")]
  [TestCase(IrBinaryOp.Equal, IrBinaryOp.LessOrEqual, "True")]
  [TestCase(IrBinaryOp.Equal, IrBinaryOp.GreaterOrEqual, "True")]
  [TestCase(IrBinaryOp.Equal, IrBinaryOp.Less, "False")]
  [TestCase(IrBinaryOp.Equal, IrBinaryOp.NotEqual, "False")]
  [TestCase(IrBinaryOp.NotEqual, IrBinaryOp.Equal, "Unknown")]
  public void EachPredicate_GivesItsConstraint_InBothViews(IrBinaryOp guard, IrBinaryOp query, string expected) {
    foreach (var (x, y) in new[] { (_i, _len), (_si, _slen) }) {
      var (analysis, here) = At([x, y], probe => Guarded(Cmp(guard, R(x), R(y)), probe));
      Assert.That(analysis.Decide(Cmp(query, R(x), R(y)), here).ToString(), Is.EqualTo(expected), $"{x.Type} {guard} then {query}");
      var mirrored = query switch { IrBinaryOp.Less => IrBinaryOp.Greater, IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual, IrBinaryOp.Greater => IrBinaryOp.Less, IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual, _ => query };
      Assert.That(analysis.Decide(Cmp(mirrored, R(y), R(x)), here).ToString(), Is.EqualTo(expected), $"{x.Type} {guard} then mirrored {mirrored}");
    }
  }

  // 10 - mixed signedness

  [Test]
  public void SignedAndUnsignedGuards_AreNotInterchangeable() {
    var (signed, here) = At([_si, _slen], probe => Guarded(Lt(_si, _slen), probe));
    Assert.That(signed.Decide(Cmp(IrBinaryOp.Less, new IrConvert(IrType.U32, R(_si)), new IrConvert(IrType.U32, R(_slen))), here), Is.EqualTo(Truth.Unknown));
    Assert.That(signed.MaxDifference(R(_si), R(_slen), Signedness.Unsigned, here), Is.Null);
    Assert.That(signed.MaxDifference(R(_si), R(_slen), Signedness.Signed, here), Is.EqualTo((BigInteger?)(-1)));

    var (unsigned, there) = At([_si, _slen], probe => Guarded(Cmp(IrBinaryOp.Less, new IrConvert(IrType.U32, R(_si)), new IrConvert(IrType.U32, R(_slen))), probe));
    Assert.That(unsigned.Decide(Lt(_si, _slen), there), Is.EqualTo(Truth.Unknown));
    Assert.That(unsigned.MaxDifference(R(_si), R(_slen), Signedness.Unsigned, there), Is.EqualTo((BigInteger?)(-1)));
  }

  [Test]
  public void Extensions_AreEqualitiesInTheMatchingView() {
    var wide = new IrLocal("w", IrType.U64);
    var swide = new IrLocal("sw", IrType.I64);
    var function = Function([_i, _si, _len], new IrDeclare(wide, new IrConvert(IrType.U64, R(_i))), new IrDeclare(swide, new IrConvert(IrType.I64, R(_si))),
      new IrIf(Lt(_i, _len), Block(new IrReturn(K(1))), null), new IrReturn(K(0)));
    var then = ((IrIf)function.Body.Statements[2]).Then;
    var analysis = new RelationalAnalysis(function);
    var point = ProgramPoint.Entry(then);

    Assert.That(analysis.Decide(Cmp(IrBinaryOp.Less, R(wide), new IrConvert(IrType.U64, R(_len))), point), Is.EqualTo(Truth.True));
    Assert.That(analysis.MaxDifference(R(swide), R(_si), Signedness.Signed, point), Is.EqualTo((BigInteger?)0));
    Assert.That(analysis.MaxDifference(new IrConvert(IrType.U64, R(_i)), R(_i), Signedness.Unsigned, point), Is.EqualTo((BigInteger?)0));
    Assert.That(analysis.MaxDifference(new IrConvert(IrType.U64, R(_si)), R(_si), Signedness.Unsigned, point), Is.Null, "a sign extension is no equality in the unsigned view");
    Assert.That(analysis.Decide(Cmp(IrBinaryOp.Less, new IrConvert(IrType.I64, R(_i)), new IrConvert(IrType.I64, R(_len))), point), Is.EqualTo(Truth.True));
  }

  // Where constraints die

  [Test]
  public void AWriteBetweenTheGuardAndThePoint_KillsTheConstraint() {
    var then = Block(new IrAssign(_i, K(7)), new IrReturn(K(1)));
    var function = Function([_i, _len], new IrIf(Lt(_i, _len), then, null), new IrReturn(K(0)));
    var analysis = new RelationalAnalysis(function);

    Assert.That(analysis.Decide(Lt(_i, _len), ProgramPoint.Entry(then)), Is.EqualTo(Truth.True));
    Assert.That(analysis.Decide(Lt(_i, _len), new ProgramPoint(then, 1)), Is.EqualTo(Truth.Unknown));
  }

  [Test]
  public void ALoopTheWayPassesThrough_KillsWhatItWrites() {
    var probe = Block();
    var inner = new IrWhile(R(C), Block(new IrIf(R(C), probe, null), new IrAssign(_i, Plus(_i, 1))));
    var function = Function([_i, _len, _n, C], new IrIf(Op(IrBinaryOp.LogicalAnd, Lt(_i, _len), Lt(_n, _len)), Block(inner), null), new IrReturn(K(0)));
    var analysis = new RelationalAnalysis(function);

    Assert.That(analysis.Decide(Lt(_i, _len), ProgramPoint.Entry(probe)), Is.EqualTo(Truth.Unknown));
    Assert.That(analysis.Decide(Lt(_n, _len), ProgramPoint.Entry(probe)), Is.EqualTo(Truth.True));
  }

  [Test]
  public void AnIfThatCannotFallThrough_LeavesItsNegationBehind() {
    var function = Function([_i, _len, C],
      new IrIf(Cmp(IrBinaryOp.GreaterOrEqual, R(_i), R(_len)), Block(new IrReturn(K(1))), null),
      new IrIf(R(C), Block(new IrBlock([new IrReturn(K(2))])), Block()),
      new IrIf(R(C), Block(), Block(new IrThrow(K(3)))),
      new IrReturn(K(0)));
    var analysis = new RelationalAnalysis(function);

    Assert.That(analysis.Decide(Lt(_i, _len), new ProgramPoint(function.Body, 1)), Is.EqualTo(Truth.True));
    Assert.That(analysis.Decide(Lt(_i, _len), new ProgramPoint(function.Body, 3)), Is.EqualTo(Truth.True));

    var written = Function([_i, _len], new IrIf(Lt(_i, _len), Block(new IrReturn(K(1))), Block(new IrAssign(_i, K(0)))), new IrReturn(K(0)));
    Assert.That(new RelationalAnalysis(written).Decide(Lt(_len, _i), new ProgramPoint(written.Body, 1)), Is.EqualTo(Truth.Unknown));

    var elseExits = Function([_i, _len], new IrIf(Lt(_i, _len), Block(), Block(new IrContinue())), new IrReturn(K(0)));
    Assert.That(new RelationalAnalysis(elseExits).Decide(Lt(_i, _len), new ProgramPoint(elseExits.Body, 1)), Is.EqualTo(Truth.True));
  }

  [Test]
  public void ALoopNoBreakLeaves_LeavesItsNegatedCondition() {
    IrStmt Counting(IrStmt loop) => loop;
    var whileLoop = new IrWhile(Lt(_i, _len), Block(new IrAssign(_i, Plus(_i, 1))));
    var forLoop = new IrFor(Lt(_i, _len), Block(), Block(new IrAssign(_i, Plus(_i, 1))));
    var doLoop = new IrDoWhile(Block(new IrAssign(_i, Plus(_i, 1))), Lt(_i, _len));
    var breaking = new IrWhile(Lt(_i, _len), Block(new IrIf(R(C), Block(new IrBreak()), null), new IrAssign(_i, Plus(_i, 1))));
    var nestedBreak = new IrWhile(Lt(_i, _len), Block(new IrWhile(R(C), Block(new IrBreak())), new IrSwitch(R(_n), [new IrSwitchSection([], true, Block(new IrBreak()))]), new IrAssign(_i, Plus(_i, 1))));

    foreach (var (loop, expected) in new (IrStmt Loop, Truth Expected)[] { (whileLoop, Truth.False), (forLoop, Truth.False), (doLoop, Truth.False), (breaking, Truth.Unknown), (nestedBreak, Truth.False) }) {
      var function = Function([_i, _len, _n, C], Counting(loop), new IrReturn(K(0)));
      Assert.That(new RelationalAnalysis(function).Decide(Lt(_i, _len), new ProgramPoint(function.Body, 1)), Is.EqualTo(expected), loop.GetType().Name);
    }
  }

  [Test]
  public void AForLoop_GuardsItsBodyButNotItsStep() {
    var body = Block();
    var step = Block(new IrAssign(_i, Plus(_i, 1)));
    var function = Function([_i, _len], new IrFor(Lt(_i, _len), body, step), new IrReturn(K(0)));
    var analysis = new RelationalAnalysis(function);

    Assert.That((analysis.Decide(Lt(_i, _len), ProgramPoint.Entry(body)), analysis.Decide(Lt(_i, _len), ProgramPoint.Entry(step))), Is.EqualTo((Truth.True, Truth.Unknown)));
  }

  // 2 - the case of PB-Compiler's O0157: IF n <= 99 THEN FOR i = 0 TO n: a(i) = i: NEXT

  [Test]
  public void AForCounterUpToAGuardedBound_StaysBelowTheGuardsConstant() {
    var body = Block();
    var step = Block(new IrAssign(_i, Plus(_i, 1)));
    var loop = Block(new IrDeclare(_i, K(0)), new IrFor(Cmp(IrBinaryOp.LessOrEqual, R(_i), R(_n)), body, step));
    var function = Function([_n], new IrIf(Cmp(IrBinaryOp.LessOrEqual, R(_n), K(99)), loop, null), new IrReturn(K(0)));
    var analysis = new RelationalAnalysis(function);

    Assert.That(analysis.Decide(Cmp(IrBinaryOp.LessOrEqual, R(_i), K(99)), ProgramPoint.Entry(body)), Is.EqualTo(Truth.True));
    Assert.That(analysis.Decide(Cmp(IrBinaryOp.Less, R(_i), K(99)), ProgramPoint.Entry(body)), Is.EqualTo(Truth.Unknown));
    Assert.That(analysis.Decide(Cmp(IrBinaryOp.LessOrEqual, R(_i), K(99)), ProgramPoint.Entry(step)), Is.EqualTo(Truth.Unknown));
  }

  [Test]
  public void OtherStatementsOnTheWay_KillWhatTheyWrite() {
    var section = Block();
    var function = Function([_i, _len, _n], new IrIf(Lt(_i, _len), Block(new IrSwitch(R(_n), [new IrSwitchSection([1L], false, section)])), null), new IrReturn(K(0)));
    Assert.That(new RelationalAnalysis(function).Decide(Lt(_i, _len), ProgramPoint.Entry(section)), Is.EqualTo(Truth.True));

    var writing = Block();
    var killing = Function([_i, _len, _n], new IrIf(Lt(_i, _len), Block(new IrSwitch(Op(IrBinaryOp.Add, R(_n), K(0)), [new IrSwitchSection([1L], false, Block(new IrAssign(_i, K(0)))), new IrSwitchSection([2L], false, writing)])), null), new IrReturn(K(0)));
    Assert.That(new RelationalAnalysis(killing).Decide(Lt(_i, _len), ProgramPoint.Entry(writing)), Is.EqualTo(Truth.Unknown));
  }

  [Test]
  public void AnEscapingVariable_HasNoRelation() {
    var taken = new IrIntrinsic(IrIntrinsicOp.AddressOf, IrType.Pointer(IrType.U32), [R(_i)]);
    var (analysis, here) = At([_i, _len], probe => Guarded(Lt(_i, _len), probe, new IrExprStmt(taken)));

    Assert.That(analysis.Decide(Lt(_i, _len), here), Is.EqualTo(Truth.Unknown));
  }

  [Test]
  public void ContradictoryGuards_DecideNothing() {
    var (analysis, here) = At([_i, _len], probe => Guarded(Op(IrBinaryOp.LogicalAnd, Lt(_i, _len), Lt(_len, _i)), probe));

    Assert.That(analysis.Decide(Lt(_i, _len), here), Is.EqualTo(Truth.Unknown));
    Assert.That(analysis.MaxDifference(R(_i), R(_len), Signedness.Unsigned, here), Is.Null);
    Assert.That(analysis.At(R(_i), here).IsUnreachable, Is.True);
  }

  [Test]
  public void ConditionsItCannotUse_AddNothing() {
    var call = new IrCall("g", IrType.U32, []);
    foreach (var condition in new[] { Cmp(IrBinaryOp.Less, R(_i), call), Cmp(IrBinaryOp.NotEqual, R(_i), R(_len)), Cmp(IrBinaryOp.Less, R(_i), R(_i)), R(C),
      Op(IrBinaryOp.LogicalOr, Lt(_i, _len), R(C)), Cmp(IrBinaryOp.Less, new IrConst(IrType.F64, 0), new IrConst(IrType.F64, 1)) }) {
      var (analysis, here) = At([_i, _len, C], probe => Guarded(condition, probe));
      Assert.That(analysis.ConstraintsAt(here).Count, Is.Zero, condition.ToString());
    }
  }

  [Test]
  public void LogicalOperators_AreDecided() {
    var (analysis, here) = At([_i, _len, C], probe => Guarded(Lt(_i, _len), probe));
    Truth Decide(IrExpr condition) => analysis.Decide(condition, here);

    Assert.That(Decide(new IrUnary(IrUnaryOp.LogicalNot, Lt(_i, _len))), Is.EqualTo(Truth.False));
    Assert.That(Decide(Op(IrBinaryOp.LogicalAnd, Lt(_i, _len), R(C))), Is.EqualTo(Truth.Unknown));
    Assert.That(Decide(Op(IrBinaryOp.LogicalOr, R(C), Lt(_i, _len))), Is.EqualTo(Truth.True));
    Assert.That(Decide(Op(IrBinaryOp.LogicalAnd, Lt(_i, _len), Cmp(IrBinaryOp.LessOrEqual, R(_i), R(_len)))), Is.EqualTo(Truth.True));
    Assert.That(Decide(Op(IrBinaryOp.LogicalAnd, R(C), Lt(_len, _i))), Is.EqualTo(Truth.False));
    Assert.That(Decide(R(C)), Is.EqualTo(Truth.Unknown));
    Assert.That(Decide(Cmp(IrBinaryOp.Less, R(_i), new IrCall("g", IrType.U32, []))), Is.EqualTo(Truth.Unknown));
    Assert.That(Decide(Cmp(IrBinaryOp.Less, R(_i), Plus(_i, 0))), Is.EqualTo(Truth.False));
  }

  // The facade, the manager and the arguments

  [Test]
  public void TheFacadeAndTheManager_ServeTheDomain() {
    var (analysis, here) = At([_i, _len], probe => Guarded(Lt(_i, _len), probe));
    var function = analysis.Function;
    var manager = new AnalysisManager(function).Provide(RelationalAnalysis.Key);
    var fact = manager.Facts.RelationalAt(R(_i), here);

    Assert.That(fact.Against(R(_len), Signedness.Unsigned), Is.EqualTo((BigInteger?)(-1)));
    Assert.That(fact.ToString(), Is.EqualTo("i - len <= -1 (unsigned)"));
    Assert.That(manager.Facts.MaxDifference(R(_i), R(_len), Signedness.Unsigned, here), Is.EqualTo((BigInteger?)(-1)));
    Assert.That(manager.Facts.MaxDifference(R(_i), R(_len), Signedness.Signed, here), Is.Null);
    Assert.That(manager.Facts.Relation(R(_i), IrBinaryOp.Less, R(_len), here), Is.EqualTo(Truth.True));
    Assert.That(new ValueFacts(function).RelationalAt(R(_i), here).IsUnknown, Is.True);
    Assert.That(RelationalAnalysis.Key.Name, Is.EqualTo("relational"));
    Assert.That(analysis.Explain(R(_i), here).Because, Is.Empty);
    Assert.That(analysis.At(new IrConst(IrType.F64, 0), here).IsUnknown, Is.True);
    Assert.That(analysis.At(new IrCall("g", IrType.U32, []), here).IsUnknown, Is.True);
    Assert.That(() => manager.Facts.Relation(R(_i), IrBinaryOp.Add, R(_len), here), Throws.InstanceOf<ArgumentOutOfRangeException>());
    Assert.That(() => RelationalFacts.RelationalAt(null!, R(_i), here), Throws.ArgumentNullException);
    Assert.That(() => RelationalFacts.MaxDifference(null!, R(_i), R(_len), Signedness.Unsigned, here), Throws.ArgumentNullException);
    Assert.That(() => RelationalFacts.Relation(null!, R(_i), IrBinaryOp.Less, R(_len), here), Throws.ArgumentNullException);
    Assert.That(() => new RelationalAnalysis(null!), Throws.ArgumentNullException);
    Assert.That(() => analysis.ConstraintsAt(ProgramPoint.Entry(Block())), Throws.ArgumentException);
  }

  [Test]
  public void ACollectionOutOfItsBudget_IsUnknownThroughTheFacade() {
    var (analysis, here) = At([_i, _len], probe => Guarded(Lt(_i, _len), probe, new IrDeclare(_j, K(0))));
    var facts = new ValueFacts(analysis.Function).Add(new RelationalAnalysis(analysis.Function, budget: 0));

    Assert.That(facts.Decide(Lt(_i, _len), here), Is.EqualTo(Truth.Unknown));
    Assert.That(facts.Diagnostics.Single().ToString(), Does.StartWith("info PLY0301: analysis 'relational'"));
  }

  // 11 - soundness under execution

  /// <summary>Every bound and decision holds on the observed values, on 25 random functions with 16 inputs each.</summary>
  [Test]
  public void BoundsAreSoundOnRandomFunctions() => AssertSound(25, exhaustive: false);

  /// <summary>Every bound and decision holds on 5 000 random functions from seed 314, 16 inputs each.</summary>
  [Test, Category("Slow")]
  public void BoundsAreSoundOnFiveThousandRandomFunctions() => AssertSound(5_000, exhaustive: false);

  /// <summary>Every bound and decision holds on 40 random functions for every input of 12 bits, 6 per parameter.</summary>
  [Test, Category("Slow")]
  public void BoundsAreSoundForEveryTwelveBitInput() => AssertSound(40, exhaustive: true);

  private static bool IsComparison(IrBinaryOp op) => op is IrBinaryOp.Equal or IrBinaryOp.NotEqual or IrBinaryOp.Less or IrBinaryOp.LessOrEqual or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual;

  private static bool IsPure(IrExpr expression) => IrTree.Nodes(expression).All(node => node is IrConst or IrLocalRef or IrBinary or IrUnary or IrConvert);

  private static void AssertSound(int functions, bool exhaustive) {
    var (violations, bounds, decided) = (0, 0, 0);
    for (var index = 0; index < functions; ++index) {
      var function = RandomIr.Generate(314 + index);
      var analysis = new RelationalAnalysis(function);
      var layout = new FunctionLayout(function);
      var locals = function.Parameters.Concat(function.Locals).ToList();
      var comparisons = Blocks(function).SelectMany(block => block.Statements).SelectMany(IrTree.Nodes).OfType<IrBinary>()
        .Where(node => IsComparison(node.Op) && IsPure(node)).Cast<IrExpr>().Distinct().ToList();
      var claims = new Dictionary<ProgramPoint, List<DifferenceBound>>();
      var decisions = new Dictionary<ProgramPoint, List<(IrExpr Comparison, Truth Truth)>>();
      foreach (var block in Blocks(function))
        for (var statement = 0; statement <= block.Statements.Count; ++statement) {
          var point = new ProgramPoint(block, statement);
          bool Defined(IrExpr expression) => IrTree.Nodes(expression).OfType<IrLocalRef>().All(reference => layout.Defined(reference.Local, point));
          claims[point] = [.. locals.Where(local => layout.Defined(local, point)).SelectMany(local => analysis.At(R(local), point).Bounds).Where(bound => Defined(bound.Y))];
          decisions[point] = [.. comparisons.Where(Defined).Select(comparison => (comparison, analysis.Decide(comparison, point))).Where(pair => pair.Item2 != Truth.Unknown)];
          bounds += claims[point].Count;
          decided += decisions[point].Count;
        }

      var watcher = new Watcher(claims, decisions);
      var random = new Random(index);
      var inputs = exhaustive
        ? Enumerable.Range(0, 1 << 12).Select(bits => new object[] { (uint)(bits & 63), (uint)(bits >> 6) })
        : Enumerable.Range(0, 16).Select(_ => new object[] { (uint)random.Next(0, 9), (uint)random.Next() });
      foreach (var input in inputs)
        try {
          IrInterpreter.Call(new IrModule("checked", [function]), function.Name, input, watcher, 100_000);
        } catch (Exception exception) when (exception is IrException or IrBudgetException) {
          // What the run observed until it stopped is still checked.
        }

      violations += watcher.Violations;
    }

    Assert.That((violations, bounds > 0, decided > 0), Is.EqualTo((0, true, true)));
  }

  /// <summary>Evaluates both sides of every bound claimed at a point each time a run reaches it.</summary>
  private sealed class Watcher(Dictionary<ProgramPoint, List<DifferenceBound>> claims, Dictionary<ProgramPoint, List<(IrExpr Comparison, Truth Truth)>> decisions) : IIrObserver {

    public int Violations { get; private set; }

    public void Reached(IrBlock block, int index, IrObservation state) {
      var point = new ProgramPoint(block, index);
      foreach (var (comparison, truth) in decisions.GetValueOrDefault(point, []))
        if (state.Value(comparison) is IrConst observed && (observed.Value != 0) != (truth == Truth.True))
          ++this.Violations;

      foreach (var bound in claims.GetValueOrDefault(point, []))
        if (state.Value(bound.X) is IrConst x && state.Value(bound.Y) is IrConst y && Read(x, bound.View) - Read(y, bound.View) > bound.C)
          ++this.Violations;
    }

    private static BigInteger Read(IrConst constant, Signedness view) {
      var bits = (BigInteger)constant.Value & ((BigInteger.One << constant.Type.Bits) - 1);
      return view == Signedness.Signed && bits >= BigInteger.One << (constant.Type.Bits - 1) ? bits - (BigInteger.One << constant.Type.Bits) : bits;
    }

  }

}
