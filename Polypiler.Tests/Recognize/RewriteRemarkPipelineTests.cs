using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Recognize;

/// <summary>
/// The structured remarks of the optimizer (#1998): every application with its proof and every refusal
/// with its reason code and site, and a rule whose check throws refused as an internal error.
/// </summary>
[TestFixture]
public sealed class RewriteRemarkPipelineTests {

  private const string Rotate = "public static uint F(uint x) => (x << 8) | (x >> 24);";
  private const string Abs = "public static int G(int x) => x < 0 ? -x : x;";
  private const string Load = "public static uint F(byte[] b, int i) => (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24);";

  private static IrModule Module(string methods) => PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(methods));

  private static OptimizationResult Optimized(string methods, OptimizerOptions? options = null) => Optimizer.Run(Module(methods), options ?? RecognitionFixtures.Options);

  private sealed class InconclusiveProver : IRecognitionProver {
    public RecognitionProof Prove(string id, IrExpr before, IrExpr after, RuleContext context) => new(false, "proof unknown");
  }

  /// <summary>A rule whose check fails; it lives in the test assembly, which the guard of rule failures leaves alone.</summary>
  private sealed class Throwing(Exception exception) : IrRule("O0999", "throws in its check") {
    public override bool TryApply(IrExpr expression, RuleContext context, [NotNullWhen(true)] out IrExpr? replacement) => throw exception;
  }

  private sealed class Stop(string message) : RecognitionStopException(message);

  [Test]
  public void AppliedRemarks_CarryTheirProof() {
    var remarks = Optimized(Rotate + " " + Abs).Remarks.OfType<AppliedRemark>().ToList();
    Assert.That(remarks, Has.Member(new AppliedRemark("O0100", new("F", "1"), null)));
    Assert.That(remarks, Has.Member(new AppliedRemark("O0121", new("G", "1"), "smt-bitvector", "Abs.i32[wrap] from compare-select")));
  }

  /// <summary>One site, three rules, three reasons: two shapes and the contract.</summary>
  [Test]
  public void OneSite_CanHaveSeveralRefusals() {
    var result = Optimized(Load, RecognitionFixtures.Options with { Contract = CompatibilityContract.Hardware });
    var refusals = result.Remarks.OfType<RefusedRemark>().ToList();
    Assert.That(refusals.Select(remark => (remark.Rule, remark.Reason)), Is.EquivalentTo(new[] {
      ("O0106", RefusalReason.Shape), ("O0140", RefusalReason.Contract), ("O0125", RefusalReason.Shape)
    }));
    Assert.That(refusals.Select(remark => remark.Site).Distinct(), Is.EqualTo(new[] { new RemarkSite("F", "1") }));
    Assert.That(refusals.Single(remark => remark.Rule == "O0125").Detail, Is.EqualTo("more than one variable"));
  }

  [Test]
  public void ARefutedOrUnshownProof_IsRefusedForProof() {
    var result = Optimized(Abs, RecognitionFixtures.Options with { Prover = new InconclusiveProver() });
    Assert.That(result.Remarks, Has.Member(new RefusedRemark("O0121", new("G", "1"), RefusalReason.Proof, "proof unknown")));
    Assert.That(result.Remarks.OfType<AppliedRemark>().Select(remark => remark.Rule), Has.No.Member("O0121"));
  }

  [Test]
  public void AFunctionNoRuleLooksAt_HasNoRemarks() => Assert.That(Optimized("public static int F(int x) => x;").Remarks, Is.Empty);

  [Test]
  public void TheLevelNone_HasNoRemarks()
    => Assert.That(Optimized(Rotate, RecognitionFixtures.Options with { Level = OptimizationLevel.None }).Remarks, Is.Empty);

  /// <summary>A refusal met again in a later pass is one remark.</summary>
  [Test]
  public void ARemark_IsListedOnce() {
    var remarks = Optimized(Load, RecognitionFixtures.Options with { Contract = CompatibilityContract.Hardware }).Remarks;
    Assert.That(remarks, Is.Unique);
  }

  [TestCase("operand may trap or have effects", RefusalReason.Effects)]
  [TestCase("loop body has effects", RefusalReason.Effects)]
  [TestCase("checked arithmetic", RefusalReason.TrapOrder)]
  [TestCase("non-wrapping arithmetic", RefusalReason.TrapOrder)]
  [TestCase("input may be zero", RefusalReason.Bounds)]
  [TestCase("reciprocal is not exact for the operand range", RefusalReason.Bounds)]
  [TestCase("multiplication may wrap", RefusalReason.Bounds)]
  [TestCase("divisor out of range", RefusalReason.Bounds)]
  [TestCase("expression too large", RefusalReason.Profitability)]
  [TestCase("coefficient is trivial", RefusalReason.Profitability)]
  [TestCase("more than one variable", RefusalReason.Shape)]
  [TestCase("", RefusalReason.Shape)]
  public void TheWordsOfARefusal_GiveItsCode(string detail, RefusalReason reason) => Assert.That(RuleContext.ReasonOf(detail), Is.EqualTo(reason));

  /// <summary>Outside a pipeline nobody says which statement an attempt is at: the site is the function.</summary>
  [Test]
  public void ARefusalOutsideAPipeline_IsAtTheFunction() {
    var remarks = new List<RefusedRemark>();
    var notes = new List<string>();
    var context = new RuleContext(Module(Rotate).Functions.Single(), RuleTarget.Neutral) { Remark = remarks.Add, Note = notes.Add };
    context.Refuse("O0102", "checked arithmetic");
    Assert.That(remarks, Is.EqualTo(new[] { new RefusedRemark("O0102", new("F", ""), RefusalReason.TrapOrder, "checked arithmetic") }));
    Assert.That(notes, Is.EqualTo(new[] { "O0102 not applied: checked arithmetic" }));
    // Without a sink the refusal goes nowhere, and nothing fails.
    Assert.That(() => new RuleContext(Module(Rotate).Functions.Single(), RuleTarget.Neutral).Refuse("O0102", RefusalReason.Bounds, "x"), Throws.Nothing);
  }

  /// <summary>A rule whose check throws is refused with the error, the event is raised, and the other rules still run.</summary>
  [Test]
  public void ARuleThatThrows_IsRefusedWithTheError_AndThePipelineGoesOn() {
    var failures = new List<(IrRule Rule, RefusedRemark Remark)>();
    void Record(IrRule rule, RefusedRemark remark) => failures.Add((rule, remark));
    var throwing = new Throwing(new InvalidOperationException("broken check"));
    var options = RecognitionFixtures.Options with { Rules = new RuleTable([throwing, .. RuleTable.Default.Rules]) };
    Optimizer.RuleFailed += Record;
    OptimizationResult result;
    try {
      result = Optimized(Rotate, options);
    } finally {
      Optimizer.RuleFailed -= Record;
    }

    var refusal = new RefusedRemark("O0999", new("F", "1"), RefusalReason.Error, "System.InvalidOperationException: broken check");
    Assert.That(result.Remarks, Has.Member(refusal));
    Assert.That(result.Notes, Has.Member("O0999 not applied: System.InvalidOperationException: broken check"));
    Assert.That(result.Applications.Select(application => application.Id), Has.Member("O0100"));
    Assert.That(failures.Where(failure => failure.Rule == throwing).Select(failure => failure.Remark).Distinct(), Is.EqualTo(new[] { refusal }));
  }

  /// <summary>A prover that stops the compilation is not a failure of the rule: the stop goes through.</summary>
  [Test]
  public void AStop_GoesThrough() {
    var options = RecognitionFixtures.Options with { Rules = new RuleTable([new Throwing(new Stop("out of time"))]) };
    Assert.That(() => Optimized(Rotate, options), Throws.TypeOf<Stop>().With.Message.EqualTo("out of time"));
  }

  /// <summary><c>translate</c> reports a failed rule as the warning <c>PLY0401</c>; the other remarks are no diagnostics.</summary>
  [Test]
  public void TranslateReportsAFailedRule_AsAWarning() {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var context = new CliContext(output, error, "", DiagnosticsFormat.Text, false, Directory.GetCurrentDirectory());
    var result = new OptimizationResult(Module(Rotate), []) {
      Remarks = [
        new AppliedRemark("O0100", new("F", "1"), null),
        new RefusedRemark("O0102", new("F", "1"), RefusalReason.Shape, "more than one variable"),
        new RefusedRemark("O0999", new("F", "2"), RefusalReason.Error, "System.InvalidOperationException: broken check")
      ]
    };
    TranslateCommand.ReportRuleFailures(result, context);
    Assert.That(error.ToString().TrimEnd(), Is.EqualTo(
      "polypiler: warning PLY0401: internal error in rule O0999 at 'F' statement 2: System.InvalidOperationException: broken check; the rewrite was not applied"));
  }

  /// <summary>A rotation of an operand that can trap is refused: evaluated once, it would trap once (O0100, constant and variable count).</summary>
  [TestCase("public static uint G(uint[] a, int i) => (a[i] << 8) | (a[i] >> 24);")]
  [TestCase("public static uint G(uint[] a, int i, int n) => (a[i] << n) | (a[i] >> (32 - n));")]
  public void ARotationOfATrappingOperand_IsRefusedForItsEffects(string method) {
    var result = Optimized(method);
    Assert.That(result.Remarks, Has.Member(new RefusedRemark("O0100", new("G", "1"), RefusalReason.Effects, "operand may trap or have effects")));
    Assert.That(result.Applications.Select(application => application.Id), Has.No.Member("O0100"));
  }

  [Test]
  public void AnAppliedRemark_CarriesWhatItsProofShowed()
    => Assert.That(Optimized(Abs).Remarks, Has.Member(new AppliedRemark("O0121", new("G", "1"), "smt-bitvector", "Abs.i32[wrap] from compare-select")));

  /// <summary>Two rewrites of the same rule inside one statement are both recorded as applied remarks.</summary>
  [Test]
  public void TwoApplicationsInOneStatement_AreBothRecorded() {
    var result = Optimized("public static uint F(uint x, uint y) => ((x << 7) | (x >> 25)) ^ ((y << 13) | (y >> 19));");
    Assert.That(result.Remarks.OfType<AppliedRemark>().Count(remark => remark.Rule == "O0100"), Is.EqualTo(2));
  }

}
