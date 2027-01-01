using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Recognize;
using Polypiler.Core.Verification.Proofs;
using Polypiler.Core.Verification.Validation;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Verification.Validation.Support;

namespace Polypiler.Tests.Verification.Validation;

/// <summary>
/// Translation validation of the optimizer's rewrites (#2240): every changed pure, loop-free region is proved by the
/// solver or recorded as tested, a wrong rewrite stops the compilation with <c>PLY0309</c> and its counterexample,
/// and the validation never changes what the optimizer makes. The oracle is Z3, not the optimizer's rules.
/// </summary>
[TestFixture]
public sealed class TranslationValidatorTests {

  private static readonly IrLocal X = new("x", IrType.I32);

  [Test]
  public void ACorrectFold_IsProved() {
    var result = Pipeline(Snippet("public static uint F(uint x) => x + (1 - 1);"), new RewriteValidationFixtures.EveryFunction(new O0001ConstantFolding()));
    Assert.That(result.Validations.Select(validation => (validation.Rule, validation.Evidence)), Is.EqualTo(new[] { ("O0001", RewriteEvidence.Proved) }));
    Assert.That(result.Validations.Single().Detail, Is.EqualTo(SmtBitvectorProver.ProofClass));
  }

  [Test]
  public void AWrongRewrite_IsPLY0309_WithTheSmallestCounterexample() {
    var exception = Assert.Throws<TranslationValidationException>(() => Pipeline(Snippet("public static int F(int x) => x / 2;"), new RewriteValidationFixtures.HalvingByShift()));
    Assert.That(exception!.Diagnostic.Code, Is.EqualTo("PLY0309"));
    Assert.That(exception.Diagnostic.Message, Is.EqualTo("rewrite by 'T0001' in 'F' is not equivalent: x = -1 (before 0, after -1)"));
  }

  [Test]
  public void ASolverOutOfWork_RecordsTheRewriteAsTested() {
    var validator = new TranslationValidator { Budget = new(SolverWork: 1) };
    var result = Pipeline(Snippet("public static int F(int x) => x / 2;"), new RewriteValidationFixtures.HalvingByShift(), validator);
    Assert.That(result.Validations.Single().Evidence, Is.EqualTo(RewriteEvidence.Tested));
    Assert.That(result.Validations.Single().Detail, Is.EqualTo(SmtBitvectorProver.WorkReason));
  }

  [Test]
  public void ARegionOfOneNode_IsProvedTrivially() {
    var before = Function(new IrReturn(new IrBinary(IrBinaryOp.Add, new IrConst(IrType.I32, 2), new IrConst(IrType.I32, 1))));
    var after = Function(new IrReturn(new IrConst(IrType.I32, 3)));
    var verdicts = new TranslationValidator().Validate("O0001", before, after, false);
    Assert.That(verdicts.Select(verdict => (verdict.Region, verdict.Evidence)), Is.EqualTo(new[] { ("statement 1 expression 1", RewriteEvidence.Proved) }));
  }

  [Test]
  public void AWrongConstant_IsPLY0309_WithNoInput() {
    var before = Function(new IrReturn(new IrConst(IrType.I32, 3)));
    var after = Function(new IrReturn(new IrConst(IrType.I32, 4)));
    var exception = Assert.Throws<TranslationValidationException>(() => new TranslationValidator().Validate("O0001", before, after, false));
    Assert.That(exception!.Diagnostic.Message, Does.EndWith("is not equivalent:  (before 3, after 4)"));
  }

  [TestCase("byte")]
  [TestCase("ushort")]
  [TestCase("uint")]
  [TestCase("ulong")]
  public void FoldsAtEveryWidth_AreProved(string type) {
    var result = Pipeline(Snippet($"public static {type} F({type} x) => ({type})(x | 0);"), new RewriteValidationFixtures.EveryFunction(new O0001ConstantFolding()));
    Assert.That(result.Validations, Is.Not.Empty);
    Assert.That(result.Validations.Select(validation => validation.Evidence), Is.All.EqualTo(RewriteEvidence.Proved));
  }

  [Test]
  public void APropagatedConstant_IsCheckedAgainstItsDefinition() {
    var before = Function(new IrDeclare(X, new IrConst(IrType.I32, 5)), new IrReturn(new IrBinary(IrBinaryOp.Add, new IrLocalRef(X), new IrConst(IrType.I32, 1))));
    var after = Function(new IrDeclare(X, new IrConst(IrType.I32, 5)), new IrReturn(new IrConst(IrType.I32, 6)));
    Assert.That(new TranslationValidator().Validate("O0003", before, after, false).Single().Evidence, Is.EqualTo(RewriteEvidence.Proved));
  }

  [Test]
  public void ARewriteTheBranchConditionJustifies_IsProved() {
    var result = Pipeline(Snippet("public static int F(int x) { if (x >= 0) return x / 2; return 0; }"), new RewriteValidationFixtures.HalvingByShift());
    Assert.That(result.Validations.Single().Evidence, Is.EqualTo(RewriteEvidence.Proved));
  }

  [Test]
  public void AWrongRewriteInALoop_IsTestedOnly_ForItsInputsAreAbstracted() {
    var result = Pipeline(Snippet("public static int F(int x) { var s = 0; for (var i = 0; i < x; ++i) s = s / 2; return s; }"), new RewriteValidationFixtures.HalvingByShift());
    Assert.That(result.Validations.Select(validation => (validation.Evidence, validation.Detail)), Is.EqualTo(new[] { (RewriteEvidence.Tested, TranslationValidator.Abstracted) }));
  }

  [Test]
  public void AWrongRewriteUnderAnAssumedFact_IsTestedOnly() {
    var before = Function(new IrReturn(new IrBinary(IrBinaryOp.Divide, new IrLocalRef(X), new IrConst(IrType.I32, 2))));
    var after = Function(new IrReturn(new IrBinary(IrBinaryOp.ShiftRight, new IrLocalRef(X), new IrConst(IrType.I32, 1))));
    Assert.That(new TranslationValidator().Validate("T0001", before, after, true).Single().Detail, Is.EqualTo(TranslationValidator.Abstracted));
  }

  [Test]
  public void AStatementRemoved_IsTestedAsReshaped() {
    var before = Function(new IrDeclare(X, new IrConst(IrType.I32, 5)), new IrReturn(new IrConst(IrType.I32, 1)));
    var after = Function(new IrReturn(new IrConst(IrType.I32, 1)));
    Assert.That(new TranslationValidator().Validate("O0005", before, after, false).Select(verdict => (verdict.Region, verdict.Detail)),
      Is.EqualTo(new[] { ("body", TranslationValidator.Reshaped) }));
  }

  [Test]
  public void AChangeAfterAnUnprovedOne_IsNotRefutedOverWhatThatOneWrote() {
    // y is written by a change the walk cannot encode; a later change that reads y may not be blamed for it.
    var y = new IrLocal("y", IrType.I32);
    var call = new IrCall("G", IrType.I32, [new IrLocalRef(X)]);
    var before = Function(new IrDeclare(y, call), new IrReturn(new IrBinary(IrBinaryOp.Divide, new IrLocalRef(y), new IrConst(IrType.I32, 2))));
    var after = Function(new IrDeclare(y, call with { Arguments = [new IrConst(IrType.I32, 1)] }),
      new IrReturn(new IrBinary(IrBinaryOp.ShiftRight, new IrLocalRef(y), new IrConst(IrType.I32, 1))));
    var verdicts = new TranslationValidator().Validate("T0001", before, after, false);
    Assert.That(verdicts.Select(verdict => verdict.Evidence), Is.All.EqualTo(RewriteEvidence.Tested));
    Assert.That(verdicts.Last().Detail, Is.EqualTo(TranslationValidator.Diverged));
  }

  [Test]
  public void AnUnchangedFunction_HasNoVerdict()
    => Assert.That(new TranslationValidator().Validate("O0001", Function(new IrReturn(new IrLocalRef(X))), Function(new IrReturn(new IrLocalRef(X))), false), Is.Empty);

  [Test]
  public void AnUnavailableSolver_RecordsTheRewriteAsTested() {
    var before = Function(new IrReturn(new IrBinary(IrBinaryOp.Divide, new IrLocalRef(X), new IrConst(IrType.I32, 2))));
    var after = Function(new IrReturn(new IrBinary(IrBinaryOp.ShiftRight, new IrLocalRef(X), new IrConst(IrType.I32, 1))));
    Assert.That(new TranslationValidator(new UnavailableSolver()).Validate("T0001", before, after, false).Single().Detail, Is.EqualTo(TranslationValidator.Unavailable));
  }

  [Test]
  public void TheRulesOfTheOptimizer_AreValidatedToo() {
    var module = Snippet("public static uint F(uint x) => (x << 3) | (x >> 29);");
    var result = Optimizer.Run(module, new OptimizerOptions { Prover = new SmtRecognitionProver(), ValidateRewrites = new TranslationValidator() });
    Assert.That(result.Applications, Is.Not.Empty);
    Assert.That(result.Validations.Select(validation => validation.Rule), Is.EquivalentTo(result.Applications.Select(application => application.Id).Distinct()));
  }

  /// <summary>The prototype set (PRD §19): no rewrite is refuted, validation changes nothing, and the share proved is recorded.</summary>
  [TestCaseSource(typeof(PrototypeFixture), nameof(PrototypeFixture.Names))]
  public void EveryPrototypeFixture_IsTranslatedAlikeWithValidation(string fixture) {
    var (plain, _) = RewriteValidationFixtures.Translate(fixture, null);
    var (validated, validations) = RewriteValidationFixtures.Translate(fixture, new TranslationValidator());
    Assert.That(validated, Is.EqualTo(plain));
    var proved = validations.Count(validation => validation.Evidence == RewriteEvidence.Proved);
    TestContext.Out.WriteLine($"{fixture}: {validations.Count} regions, {proved} proved, {validations.Count - proved} tested");
    foreach (var validation in validations.Where(validation => validation.Evidence == RewriteEvidence.Tested))
      TestContext.Out.WriteLine("  " + validation);
  }

  private static OptimizationResult Pipeline(IrModule module, IIrPass pass, IRewriteValidator? validator = null)
    => RewriteValidationFixtures.Pipeline(module, pass, validator ?? new TranslationValidator());

  private static IrModule Snippet(string methods) => RewriteValidationFixtures.Snippet(methods);

  private static IrFunction Function(params IrStmt[] statements) => new("F", true, IrType.I32, [X], [], new IrBlock(statements));

  /// <summary>A solver that cannot be loaded.</summary>
  private sealed class UnavailableSolver : ISmtSolver {

    public string Version => "none";

    public SmtAnswer Check(string query, IReadOnlyList<string> inputs, long work, TimeSpan timeout)
      => throw new ProverUnavailableException(Diagnostic.Create(Z3Solver.NotInstalled, null, "z3 is not installed"));

  }

}
