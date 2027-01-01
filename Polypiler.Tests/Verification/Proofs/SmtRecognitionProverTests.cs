using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;
using Polypiler.Core.Verification.Proofs;

namespace Polypiler.Tests.Verification.Proofs;

/// <summary>The tree-IR proof adapter must distinguish identities, false rewrites and inconclusive solvers.</summary>
[TestFixture]
public sealed class SmtRecognitionProverTests {

  private static readonly IrLocal _x = new("x", IrType.I32);
  private static readonly IrExpr _value = new IrLocalRef(_x);
  private static readonly RuleContext _context = new(new IrFunction("F", true, IrType.I32, [_x], [], new IrBlock([new IrReturn(_value)])), RuleTarget.Neutral);

  private sealed class Solver(SmtStatus status, string? reason = null, bool unavailable = false) : ISmtSolver {
    public string Version => "test";
    public int Calls { get; private set; }
    public SmtAnswer Check(string query, IReadOnlyList<string> constants, long work, TimeSpan timeout) {
      ++this.Calls;
      if (unavailable)
        throw new ProverUnavailableException(Diagnostic.Create(Z3Solver.NotInstalled, null, "test solver unavailable"));

      return new(status, new Dictionary<string, ulong>(), reason);
    }
  }

  [Test]
  public void FalsePermutation_IsRefutedByAConfirmedCounterexample() {
    var reverse = new IrIntrinsic(IrIntrinsicOp.BitReverse, IrType.I32, [_value]);
    Assert.That(new SmtRecognitionProver().Prove("O0105", _value, reverse, _context), Is.EqualTo(new RecognitionProof(false, "not equivalent")));
  }

  [TestCase(SmtAnswer.WorkReason, "proof work limit")]
  [TestCase("incomplete", "proof unknown")]
  public void UnknownSolver_DoesNotAuthorizeOrCacheARewrite(string reason, string expected) {
    var solver = new Solver(SmtStatus.Unknown, reason);
    var prover = new SmtRecognitionProver(solver);
    Assert.That(prover.Prove("O0105", _value, _value, _context), Is.EqualTo(new RecognitionProof(false, expected)));
    Assert.That(prover.Prove("O0105", _value, _value, _context).Proved, Is.False);
    Assert.That(solver.Calls, Is.EqualTo(2));
  }

  /// <summary>
  /// A proof that runs out of time before its work is no refusal: a refusal would let the machine's
  /// speed choose the rewrite. It stops the compilation with PLY0400, naming the rule and the time
  /// limit, and nothing is cached (#1700).
  /// </summary>
  [Test]
  public void ASolverOutOfTime_StopsTheCompilation() {
    var solver = new Solver(SmtStatus.Unknown, SmtAnswer.TimeoutReason);
    var prover = new SmtRecognitionProver(solver) { Budget = new(SolverTimeout: TimeSpan.FromSeconds(3)) };
    var exception = Assert.Throws<ProofTimeLimitException>(() => prover.Prove("O0105", _value, _value, _context))!;
    Assert.Multiple(() => {
      Assert.That(exception.Diagnostic.Code, Is.EqualTo("PLY0400"));
      Assert.That(exception.Diagnostic.ExitCode, Is.EqualTo(ExitCode.BudgetExceeded));
      Assert.That(exception.Message, Is.EqualTo("the proof of O0105 ran out of its time limit of 3000 ms before its work limit; the rewrite chosen would depend on the speed of the machine"));
    });
    Assert.Throws<ProofTimeLimitException>(() => prover.Prove("O0105", _value, _value, _context));
    Assert.That(solver.Calls, Is.EqualTo(2));
  }

  /// <summary>
  /// The budget path, forced deterministically on the real solver: the 64-bit population count of a
  /// SWAR candidate against its bit-sum definition takes Z3 far more than a thousand units, so with a
  /// budget of a thousand it is refused, the same way every time; with the default budget it is proved.
  /// </summary>
  [Test]
  public void AProofOutOfWork_IsRefusedTheSameWayEveryTime() {
    var x = new IrLocal("x", IrType.U64);
    var value = new IrLocalRef(x);
    var context = new RuleContext(new IrFunction("F", true, IrType.U64, [x], [], new IrBlock([new IrReturn(value)])), RuleTarget.Neutral);
    var count = new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.U64, [value]);
    var halves = new IrBinary(IrBinaryOp.Add,
      new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.U64, [new IrBinary(IrBinaryOp.And, value, new IrConst(IrType.U64, 0xFFFFFFFF))]),
      new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.U64, [new IrBinary(IrBinaryOp.ShiftRightLogical, value, new IrConst(IrType.U64, 32))]));
    var starved = new SmtRecognitionProver() { Budget = new(SolverWork: 1000) };
    var verdicts = new[] { starved.Prove("O0102", count, halves, context), starved.Prove("O0102", count, halves, context) };
    Assert.That(verdicts, Is.All.EqualTo(new RecognitionProof(false, "proof work limit")));
    Assert.That(new SmtRecognitionProver().Prove("O0102", count, halves, context), Is.EqualTo(new RecognitionProof(true, SmtBitvectorProver.ProofClass)));
  }

  [Test]
  public void MissingNativeSolver_IsARefusal() {
    var prover = new SmtRecognitionProver(new Solver(SmtStatus.Unknown, unavailable: true));
    Assert.That(prover.Prove("O0105", _value, _value, _context), Is.EqualTo(new RecognitionProof(false, "proof unavailable")));
  }

  [Test]
  public void OnlyProvedObligations_AreReused() {
    var solver = new Solver(SmtStatus.Unsat);
    var prover = new SmtRecognitionProver(solver);
    Assert.That(prover.Prove("O0105", _value, _value, _context).Proved, Is.True);
    Assert.That(prover.Prove("O0105", _value, _value, _context).Proved, Is.True);
    Assert.That(solver.Calls, Is.EqualTo(1));
    Assert.That(prover.Prove("O0106", _value, _value, _context).Proved, Is.True);
    Assert.That(solver.Calls, Is.EqualTo(2), "the rule is part of the cached obligation");
  }

  [Test]
  public void FloatingPoint_IsNotPresentedAsABitvectorProof() {
    var value = new IrConst(IrType.F64, 0);
    Assert.That(new SmtRecognitionProver().Prove("O0105", value, value, _context), Is.EqualTo(new RecognitionProof(false, "unsupported proof expression")));
  }

  [TestCase(IrBinaryOp.ShiftRight)]
  [TestCase(IrBinaryOp.ShiftRightLogical)]
  public void ShiftSemantics_AreEncodedWithTheActualSignedness(IrBinaryOp operation) {
    var shifted = new IrBinary(operation, _value, new IrConst(IrType.I32, 31));
    var unsigned = new IrBinary(IrBinaryOp.ShiftRightLogical, _value, new IrConst(IrType.I32, 31));
    var proof = new SmtRecognitionProver().Prove("O0105", shifted, unsigned, _context);
    Assert.That(proof.Proved, Is.EqualTo(operation == IrBinaryOp.ShiftRightLogical));
  }

  [TestCase(8)]
  [TestCase(16)]
  [TestCase(32)]
  [TestCase(64)]
  public void UnsignedMagnitude_IsIdentity(int width) {
    var type = width switch { 8 => IrType.U8, 16 => IrType.U16, 32 => IrType.U32, _ => IrType.U64 };
    var x = new IrLocal("x", type);
    var value = new IrLocalRef(x);
    var function = new IrFunction("U", true, type, [x], [], new([new IrReturn(value)]));
    var context = new RuleContext(function, RuleTarget.Neutral);
    var absolute = new IrIntrinsic(IrIntrinsicOp.AbsWrap, type, [value]);
    Assert.That(new SmtRecognitionProver().Prove("O0121", value, absolute, context), Is.EqualTo(new RecognitionProof(true, "smt-bitvector")));
  }

  [TestCase(true)]
  [TestCase(false)]
  public void BooleanConstants_SelectTheActualArm(bool selected) {
    var negated = new IrUnary(IrUnaryOp.Negate, _value);
    var before = new IrConditional(new IrConst(IrType.Bool, selected ? 1 : 0), _value, negated);
    Assert.That(new SmtRecognitionProver().Prove("O0121", before, selected ? _value : negated, _context).Proved, Is.True);
  }

  [TestCase(IrBinaryOp.Less)]
  [TestCase(IrBinaryOp.LessOrEqual)]
  [TestCase(IrBinaryOp.Greater)]
  [TestCase(IrBinaryOp.GreaterOrEqual)]
  public void AnUnsignedZeroComparison_DoesNotProveSignedMagnitude(IrBinaryOp comparison) {
    var condition = new IrBinary(comparison, new IrConvert(IrType.U32, _value), new IrConst(IrType.U32, 0));
    var before = new IrConditional(condition, new IrUnary(IrUnaryOp.Negate, _value), _value);
    var after = new IrIntrinsic(IrIntrinsicOp.AbsWrap, IrType.I32, [_value]);
    Assert.That(new SmtRecognitionProver().Prove("O0121", before, after, _context), Is.EqualTo(new RecognitionProof(false, "not equivalent")));
  }

  [Test]
  public void UnsignedMagnitude_IsNotASignedMagnitudeOnTheSameBits() {
    var value = new IrConvert(IrType.U32, _value);
    var condition = new IrBinary(IrBinaryOp.Less, _value, new IrConst(IrType.I32, 0));
    var signedMagnitude = new IrConditional(condition, new IrBinary(IrBinaryOp.Subtract, new IrConst(IrType.U32, 0), value), value);
    var unsignedMagnitude = new IrIntrinsic(IrIntrinsicOp.AbsWrap, IrType.U32, [value]);
    Assert.That(new SmtRecognitionProver().Prove("O0121", signedMagnitude, unsignedMagnitude, _context), Is.EqualTo(new RecognitionProof(false, "not equivalent")));
  }

  [Test]
  public void AnIndependentBooleanInput_KeepsItsBooleanType() {
    var flag = new IrLocalRef(new IrLocal("flag", IrType.Bool));
    var choice = new IrConditional(flag, _value, _value);
    Assert.That(new SmtRecognitionProver().Prove("O0121", choice, _value, _context).Proved, Is.True);
  }

  [TestCase(IrIntrinsicOp.TrailingZeroCount)]
  [TestCase(IrIntrinsicOp.LeadingZeroCount)]
  public void ZeroCounts_AreTheWidthForZeroAndDifferFromEachOther(IrIntrinsicOp op) {
    var x = new IrLocal("x", IrType.U32);
    var value = new IrLocalRef(x);
    var context = new RuleContext(new IrFunction("Z", true, IrType.I32, [x], [], new([new IrReturn(new IrConst(IrType.I32, 0))])), RuleTarget.Neutral);
    var count = new IrIntrinsic(op, IrType.I32, [value]);
    var other = new IrIntrinsic(op == IrIntrinsicOp.TrailingZeroCount ? IrIntrinsicOp.LeadingZeroCount : IrIntrinsicOp.TrailingZeroCount, IrType.I32, [value]);
    var prover = new SmtRecognitionProver();
    // For x = 0 both are 32; a zero test selecting 32 or the count leaves the count unchanged.
    var guarded = new IrConditional(new IrBinary(IrBinaryOp.Equal, value, new IrConst(IrType.U32, 0)), new IrConst(IrType.I32, 32), count);
    Assert.That(prover.Prove("O0103", guarded, count, context).Proved, Is.True);
    Assert.That(prover.Prove("O0103", count, other, context), Is.EqualTo(new RecognitionProof(false, "not equivalent")));
  }

  [Test]
  public void TheTrailingZeroCountOfOne_IsZero() {
    var one = new IrIntrinsic(IrIntrinsicOp.TrailingZeroCount, IrType.I32, [new IrConst(IrType.U64, 1)]);
    var top = new IrIntrinsic(IrIntrinsicOp.LeadingZeroCount, IrType.I32, [new IrConst(IrType.U64, 1)]);
    Assert.That(new SmtRecognitionProver().Prove("O0103", one, new IrConst(IrType.I32, 0), _context).Proved, Is.True);
    Assert.That(new SmtRecognitionProver().Prove("O0103", top, new IrConst(IrType.I32, 63), _context).Proved, Is.True);
  }

  [TestCase(8)]
  [TestCase(16)]
  [TestCase(32)]
  [TestCase(64)]
  public void PopCount_IsTheSumOfEveryBit(int width) {
    var type = width switch { 8 => IrType.U8, 16 => IrType.U16, 32 => IrType.U32, _ => IrType.U64 };
    var x = new IrLocal("x", type);
    var value = new IrLocalRef(x);
    var context = new RuleContext(new IrFunction("P", true, IrType.I32, [x], [], new([new IrReturn(new IrConst(IrType.I32, 0))])), RuleTarget.Neutral);
    var count = new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.I32, [value]);
    var prover = new SmtRecognitionProver();
    Assert.That(prover.Prove("O0102", count, count, context).Proved, Is.True);
    // The lowest bit alone is a count only of the values below two.
    var lowest = new IrConvert(IrType.I32, new IrBinary(IrBinaryOp.And, value, new IrConst(type, 1)));
    Assert.That(prover.Prove("O0102", lowest, count, context), Is.EqualTo(new RecognitionProof(false, RuleContext.NotEquivalent)));
  }

  [Test]
  public void PopCountOfAllOnes_IsTheWidth() {
    var x = new IrLocal("x", IrType.U32);
    var context = new RuleContext(new IrFunction("P", true, IrType.I32, [x], [], new([new IrReturn(new IrConst(IrType.I32, 0))])), RuleTarget.Neutral);
    var ones = new IrBinary(IrBinaryOp.Or, new IrLocalRef(x), new IrConst(IrType.U32, uint.MaxValue));
    var count = new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.I32, [ones]);
    Assert.That(new SmtRecognitionProver().Prove("O0102", count, new IrConst(IrType.I32, 32), context).Proved, Is.True);
  }

  [TestCase(8)]
  [TestCase(16)]
  [TestCase(32)]
  public void ParityAndPopCount_AreDefinedBitByBit(int width) {
    var type = width switch { 8 => IrType.U8, 16 => IrType.U16, 32 => IrType.U32, _ => IrType.U64 };
    var x = new IrLocal("x", type);
    var value = new IrLocalRef(x);
    var context = new RuleContext(new IrFunction("P", true, IrType.I32, [x], [], new([new IrReturn(new IrConst(IrType.I32, 0))])), RuleTarget.Neutral);
    var parity = new IrIntrinsic(IrIntrinsicOp.Parity, IrType.I32, [value]);
    var masked = new IrBinary(IrBinaryOp.And, new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.I32, [value]), new IrConst(IrType.I32, 1));
    var prover = new SmtRecognitionProver();
    Assert.That(prover.Prove("O0110", masked, parity, context), Is.EqualTo(new RecognitionProof(true, "smt-bitvector")));
    var complement = new IrBinary(IrBinaryOp.Xor, parity, new IrConst(IrType.I32, 1));
    Assert.That(prover.Prove("O0110", complement, parity, context), Is.EqualTo(new RecognitionProof(false, "not equivalent")));
  }

  [TestCase(10, true, true)]
  [TestCase(10, false, true)]
  [TestCase(-3, true, true)]
  [TestCase(0, true, true)]
  [TestCase(11, true, false)]
  public void AProductByAConstant_IsItsSumOfShiftedCopies(long factor, bool constantOnTheRight, bool equivalent) {
    IrExpr Shl(int count) => new IrBinary(IrBinaryOp.ShiftLeft, _value, new IrConst(IrType.I32, count));
    IrExpr chain = factor switch {
      -3 => new IrBinary(IrBinaryOp.Subtract, _value, Shl(2)),
      0 => new IrBinary(IrBinaryOp.Subtract, _value, _value),
      _ => new IrBinary(IrBinaryOp.Add, Shl(3), Shl(1))
    };
    var constant = new IrConst(IrType.I32, factor);
    var product = constantOnTheRight ? new IrBinary(IrBinaryOp.Multiply, _value, constant) : new IrBinary(IrBinaryOp.Multiply, constant, _value);
    Assert.That(new SmtRecognitionProver().Prove("O0125", chain, product, _context).Proved, Is.EqualTo(equivalent));
  }

  [Test]
  public void AProductOfTwoValues_StaysAMultiplication() {
    var y = new IrLocalRef(new IrLocal("y", IrType.I32));
    var product = new IrBinary(IrBinaryOp.Multiply, _value, y);
    Assert.That(new SmtRecognitionProver().Prove("O0125", product, new IrBinary(IrBinaryOp.Multiply, y, _value), _context).Proved, Is.True);
  }

  private static readonly IrExpr _position = new IrLocalRef(new IrLocal("n", IrType.I32));

  private static IrExpr Masked(int width) => new IrBinary(IrBinaryOp.And, _position, new IrConst(IrType.I32, width - 1));

  [TestCase(IrIntrinsicOp.SetBit, IrBinaryOp.Or)]
  [TestCase(IrIntrinsicOp.ToggleBit, IrBinaryOp.Xor)]
  public void SetAndToggle_AreTheirSingleBitDefinitions(IrIntrinsicOp op, IrBinaryOp combine) {
    var single = new IrBinary(IrBinaryOp.ShiftLeft, new IrConst(IrType.I32, 1), _position);
    var before = new IrBinary(combine, _value, single);
    var after = new IrIntrinsic(op, IrType.I32, [_value, Masked(32)]);
    Assert.That(new SmtRecognitionProver().Prove("O0108", before, after, _context).Proved, Is.True);
    var wrong = new IrBinary(combine, _value, new IrBinary(IrBinaryOp.ShiftLeft, new IrConst(IrType.I32, 2), _position));
    Assert.That(new SmtRecognitionProver().Prove("O0108", wrong, after, _context), Is.EqualTo(new RecognitionProof(false, "not equivalent")));
  }

  [Test]
  public void ClearAndTest_AreTheirSingleBitDefinitions() {
    var single = new IrBinary(IrBinaryOp.ShiftLeft, new IrConst(IrType.I32, 1), _position);
    var cleared = new IrBinary(IrBinaryOp.And, _value, new IrUnary(IrUnaryOp.BitNot, single));
    Assert.That(new SmtRecognitionProver().Prove("O0108", cleared, new IrIntrinsic(IrIntrinsicOp.ClearBit, IrType.I32, [_value, Masked(32)]), _context).Proved, Is.True);
    var tested = new IrBinary(IrBinaryOp.NotEqual, new IrBinary(IrBinaryOp.And, _value, single), new IrConst(IrType.I32, 0));
    var test = new IrIntrinsic(IrIntrinsicOp.TestBit, IrType.Bool, [_value, Masked(32)]);
    var prover = new SmtRecognitionProver();
    Assert.That(prover.Prove("O0108", tested, test, _context).Proved, Is.True);
    Assert.That(prover.Prove("O0108", tested, new IrUnary(IrUnaryOp.LogicalNot, test), _context), Is.EqualTo(new RecognitionProof(false, "not equivalent")));
  }

  [Test]
  public void AnOperationThatMayTrapOnItsPosition_IsNotEncoded() {
    var unmasked = new IrIntrinsic(IrIntrinsicOp.TestBit, IrType.Bool, [_value, _position]);
    Assert.That(new SmtRecognitionProver().Prove("O0108", unmasked, unmasked, _context), Is.EqualTo(new RecognitionProof(false, "unsupported proof expression")));
  }

  [TestCase(IrIntrinsicOp.Min, IrBinaryOp.Less, true)]
  [TestCase(IrIntrinsicOp.Max, IrBinaryOp.Greater, true)]
  [TestCase(IrIntrinsicOp.Min, IrBinaryOp.Greater, false)]
  public void MinAndMax_AreTheSelectionsOfTheirComparison(IrIntrinsicOp op, IrBinaryOp comparison, bool equivalent) {
    var y = new IrLocalRef(new IrLocal("y", IrType.I32));
    var choice = new IrConditional(new IrBinary(comparison, _value, y), _value, y);
    var extreme = new IrIntrinsic(op, IrType.I32, [_value, y]);
    Assert.That(new SmtRecognitionProver().Prove("O0120", choice, extreme, _context).Proved, Is.EqualTo(equivalent));
  }

  [Test]
  public void UnsignedMinimum_IsNotTheSignedMinimumOfTheSameBits() {
    var a = new IrConvert(IrType.U32, _value);
    var b = new IrConvert(IrType.U32, new IrLocalRef(new IrLocal("y", IrType.I32)));
    var signed = new IrConvert(IrType.U32, new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [new IrConvert(IrType.I32, a), new IrConvert(IrType.I32, b)]));
    var unsigned = new IrIntrinsic(IrIntrinsicOp.Min, IrType.U32, [a, b]);
    Assert.That(new SmtRecognitionProver().Prove("O0120", signed, unsigned, _context), Is.EqualTo(new RecognitionProof(false, RuleContext.NotEquivalent)));
  }

  [Test]
  public void ARefutation_IsReportedAsTheRulesOpenCondition() {
    var notes = new List<string>();
    var context = new RuleContext(_context.Function, RuleTarget.Neutral) { Prover = new SmtRecognitionProver(), Note = notes.Add };
    var negated = new IrUnary(IrUnaryOp.Negate, _value);
    Assert.That(context.Confirm("O0120", _value, negated, "test", "subtraction may overflow"), Is.Null);
    Assert.That(context.Confirm("O0120", _value, _value, "test", "subtraction may overflow"), Is.SameAs(_value));
    var timed = new RuleContext(_context.Function, RuleTarget.Neutral) { Prover = new SmtRecognitionProver() { Budget = new(SolverTimeout: TimeSpan.Zero) }, Note = notes.Add };
    Assert.That(timed.Confirm("O0120", _value, _value, "test", "subtraction may overflow"), Is.Null);
    Assert.That(notes, Is.EqualTo(new[] { "O0120 not applied: subtraction may overflow", "O0120 not applied: proof timeout" }));
  }

  [TestCase(8)]
  [TestCase(16)]
  [TestCase(32)]
  [TestCase(64)]
  public void UnsignedSign_IsWhetherTheValueIsNonZero(int width) {
    var type = width switch { 8 => IrType.U8, 16 => IrType.U16, 32 => IrType.U32, _ => IrType.U64 };
    var x = new IrLocal("x", type);
    var value = new IrLocalRef(x);
    var context = new RuleContext(new IrFunction("U", true, IrType.I32, [x], [], new([new IrReturn(new IrConst(IrType.I32, 0))])), RuleTarget.Neutral);
    var nonZero = new IrConditional(new IrBinary(IrBinaryOp.NotEqual, value, new IrConst(type, 0)), new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 0));
    var sign = new IrIntrinsic(IrIntrinsicOp.Sign, IrType.I32, [value]);
    Assert.That(new SmtRecognitionProver().Prove("O0122", nonZero, sign, context), Is.EqualTo(new RecognitionProof(true, "smt-bitvector")));
  }

  [Test]
  public void SignedSign_SeparatesTheThreeClasses() {
    IrExpr Flag(IrBinaryOp op) => new IrConditional(new IrBinary(op, _value, new IrConst(IrType.I32, 0)), new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 0));
    var sign = new IrIntrinsic(IrIntrinsicOp.Sign, IrType.I32, [_value]);
    var prover = new SmtRecognitionProver();
    Assert.That(prover.Prove("O0122", new IrBinary(IrBinaryOp.Subtract, Flag(IrBinaryOp.Greater), Flag(IrBinaryOp.Less)), sign, _context).Proved, Is.True);
    Assert.That(prover.Prove("O0122", new IrBinary(IrBinaryOp.Subtract, Flag(IrBinaryOp.Less), Flag(IrBinaryOp.Greater)), sign, _context),
      Is.EqualTo(new RecognitionProof(false, "not equivalent")));
    Assert.That(prover.Prove("O0122", Flag(IrBinaryOp.NotEqual), sign, _context), Is.EqualTo(new RecognitionProof(false, "not equivalent")));
  }

  [Test]
  public void EqualityWithZero_IsTheComplementOfInequality() {
    var zero = new IrConst(IrType.I32, 0);
    var equal = new IrConditional(new IrBinary(IrBinaryOp.Equal, _value, zero), new IrConst(IrType.I32, 0), new IrConst(IrType.I32, 1));
    var unequal = new IrConditional(new IrBinary(IrBinaryOp.NotEqual, _value, zero), new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 0));
    Assert.That(new SmtRecognitionProver().Prove("O0122", equal, unequal, _context).Proved, Is.True);
  }

  [Test]
  public void TheSignOfAFloat_MayTrapAndIsNotProved() {
    var d = new IrLocalRef(new IrLocal("d", IrType.F64));
    var sign = new IrIntrinsic(IrIntrinsicOp.Sign, IrType.I32, [d]);
    Assert.That(new SmtRecognitionProver().Prove("O0122", sign, sign, _context), Is.EqualTo(new RecognitionProof(false, "unsupported proof expression")));
  }

  [Test]
  public void AConstantTableRead_IsTheChoiceAmongItsEntries() {
    var table = new IrModuleConst("Squares", IrType.Array(IrType.U8), [0, 1, 4, 9, 16, 25, 36, 49]);
    var index = new IrBinary(IrBinaryOp.And, _value, new IrConst(IrType.I32, 7));
    var read = new IrArrayLoad(new IrConstRef(table), index);
    var low = new IrConvert(IrType.U8, index);
    var square = new IrConvert(IrType.U8, new IrBinary(IrBinaryOp.Multiply, index, index));
    var prover = new SmtRecognitionProver();
    Assert.That(prover.Prove("O0104", read, square, _context).Proved, Is.True);
    Assert.That(prover.Prove("O0104", read, low, _context), Is.EqualTo(new RecognitionProof(false, "not equivalent")));
  }

  [Test]
  public void ATableReadThatMayTrap_IsNotEncoded() {
    var table = new IrModuleConst("Short", IrType.Array(IrType.U8), [0, 1, 2]);
    var read = new IrArrayLoad(new IrConstRef(table), new IrBinary(IrBinaryOp.And, _value, new IrConst(IrType.I32, 7)));
    Assert.That(new SmtRecognitionProver().Prove("O0104", read, read, _context), Is.EqualTo(new RecognitionProof(false, "unsupported proof expression")));
  }
}
