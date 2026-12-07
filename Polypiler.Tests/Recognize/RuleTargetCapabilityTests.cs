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
using Polypiler.Core.Verification.Manifests;
using Polypiler.Core.Verification.Proofs;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Recognize;

/// <summary>
/// The capability set of the target (#2162 step A): what the backend's legalization leaves as it is is
/// native, and a rule that would produce an operation the profile has no native form of does not apply.
/// </summary>
[TestFixture]
public sealed class RuleTargetCapabilityTests {

  private const string Rotate = "public static uint F(uint x) => (x << 8) | (x >> 24);";
  private const string Count = "public static int F(uint x) { int c = 0; while (x != 0) { x &= x - 1; c++; } return c; }";

  private static readonly IrLocal _x = new("x", IrType.U32);
  private static readonly IrIntrinsic _rotate = new(IrIntrinsicOp.RotateLeft, IrType.U32, [new IrLocalRef(_x), new IrConst(IrType.I32, 8)]);

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private static IrModule Snippet(string methods) => PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(methods));

  /// <summary>A legalization that replaces every intrinsic of one operator by a call, as a library helper does.</summary>
  private static Func<IrModule, IrModule> Replacing(IrIntrinsicOp op, List<IrModule>? asked = null) => module => {
    asked?.Add(module);
    return module with {
      Functions = [.. module.Functions.Select(function => function with {
        Body = new IrBlock([.. function.Body.Statements.Select(statement => statement is IrReturn { Value: IrIntrinsic intrinsic } && intrinsic.Op == op
          ? new IrReturn(new IrConst(intrinsic.Type, 0)) : statement)])
      })]
    };
  };

  private static OptimizationResult Optimize(IrModule module, RuleTarget target)
    => Optimizer.Run(module, new OptimizerOptions { Target = target, Prover = new SmtRecognitionProver(), Verify = true });

  /// <summary>Translates a method to a target; the exit code, the written file and the error stream.</summary>
  private (int ExitCode, string Text, string Error) Translate(string methods, string to, params string[] further) {
    var source = Path.Combine(this._directory, "Snippet.cs");
    File.WriteAllText(source, PrototypeFixture.Wrap(methods));
    var output = Path.Combine(this._directory, "out-" + Guid.NewGuid().ToString("N"));
    using var standard = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", source, "--from", "csharp", "--to", to, "--output", output, .. further], standard, error);
    var text = Directory.Exists(output) ? File.ReadAllText(Directory.GetFiles(output).Single(path => Path.GetFileName(path) != Manifest.FileName)) : "";
    return (exitCode, text, error.ToString());
  }

  [Test]
  public void Neutral_HasEveryOperation() {
    Assert.That(RuleTarget.Neutral.Native, Is.Null);
    Assert.That(RuleTarget.Neutral.Has(_rotate), Is.True);
    Assert.That(RuleTarget.Neutral.Has(IrBinaryOp.Multiply, IrType.I64), Is.True);
  }

  [Test]
  public void Legalized_RefusesANullLegalization()
    => Assert.That(() => RuleTarget.Neutral.Legalized(null!), Throws.ArgumentNullException);

  [Test]
  public void Legalized_KeepsTheCostAnswers()
    => Assert.That(new RuleTarget(true).Legalized(module => module).RemainderFromQuotient, Is.True);

  [Test]
  public void AnOperationTheLegalizationKeeps_IsNative()
    => Assert.That(RuleTarget.Neutral.Legalized(module => module).Has(_rotate), Is.True);

  [Test]
  public void AnOperationTheLegalizationReplaces_IsMissing() {
    var target = RuleTarget.Neutral.Legalized(Replacing(IrIntrinsicOp.RotateLeft));
    Assert.That(target.Has(_rotate), Is.False);
    Assert.That(target.Has(_rotate with { Op = IrIntrinsicOp.RotateRight }), Is.True);
  }

  [Test]
  public void ABinaryOperation_IsAskedWithParameterOperands() {
    var asked = new List<IrModule>();
    var target = RuleTarget.Neutral.Legalized(module => {
      asked.Add(module);
      return module with { Functions = [] };
    });
    Assert.That(target.Has(IrBinaryOp.Multiply, IrType.I64), Is.False);
    var probe = asked.Single().Functions.Single();
    Assert.That(probe.Parameters.Select(parameter => parameter.Type), Is.EqualTo(new[] { IrType.I64, IrType.I64 }));
    Assert.That(probe.ReturnType, Is.EqualTo(IrType.I64));
  }

  [Test]
  public void AProbe_KeepsItsConstantsAndMakesTheRestParameters() {
    var asked = new List<IrModule>();
    RuleTarget.Neutral.Legalized(Replacing(IrIntrinsicOp.PopCount, asked)).Has(_rotate);
    var probe = asked.Single().Functions.Single();
    Assert.That(probe.Parameters, Has.Count.EqualTo(1));
    Assert.That(probe.Body.Statements.Single(), Is.TypeOf<IrReturn>().With.Property(nameof(IrReturn.Value)).Matches<IrIntrinsic>(
      intrinsic => intrinsic.Arguments[0] is IrLocalRef { Local.Type.Kind: IrTypeKind.U32 } && intrinsic.Arguments[1] is IrConst { Value: 8 }));
  }

  [Test]
  public void EachAnswer_IsAskedOnce() {
    var asked = new List<IrModule>();
    var target = RuleTarget.Neutral.Legalized(Replacing(IrIntrinsicOp.RotateLeft, asked));
    target.Has(_rotate);
    target.Has(_rotate with { Arguments = [new IrLocalRef(new("y", IrType.U32)), new IrConst(IrType.I32, 8)] });
    Assert.That(asked, Has.Count.EqualTo(1));
    target.Has(_rotate with { Arguments = [new IrLocalRef(_x), new IrConst(IrType.I32, 9)] });
    Assert.That(asked, Has.Count.EqualTo(2));
  }

  [Test]
  public void ALegalizationThatCannotTakeTheProbe_DecidesNothing() {
    foreach (var exception in new Exception[] { new InvalidOperationException(), new NotSupportedException(), new ArgumentException() })
      Assert.That(RuleTarget.Neutral.Legalized(_ => throw exception).Has(_rotate), Is.True);
  }

  [Test]
  public void AnyOtherFailure_IsNotSwallowed()
    => Assert.That(() => RuleTarget.Neutral.Legalized(_ => throw new IndexOutOfRangeException()).Has(_rotate), Throws.TypeOf<IndexOutOfRangeException>());

  [Test]
  public void ALegalizationThatChangesTheProbe_LeavesTheOperationMissing() {
    var target = RuleTarget.Neutral.Legalized(module => module with {
      Functions = [module.Functions.Single() with { Body = new IrBlock([new IrReturn(new IrConst(IrType.U32, 1)), new IrReturn(new IrConst(IrType.U32, 2))]) }]
    });
    Assert.That(target.Has(_rotate), Is.False);
  }

  [Test]
  public void ALegalizationThatLeavesAnotherStatement_LeavesTheOperationMissing() {
    var target = RuleTarget.Neutral.Legalized(module => module with {
      Functions = [module.Functions.Single() with { Body = new IrBlock([new IrReturn(null)]) }]
    });
    Assert.That(target.Has(_rotate), Is.False);
  }

  /// <summary>A store has no value: its probe is a statement of its own, which a legalization keeps or replaces.</summary>
  [Test]
  public void AnOperationOfNoValue_IsProbedAsAStatement() {
    var store = new IrIntrinsic(IrIntrinsicOp.StoreLittle, IrType.Void,
      [new IrLocalRef(new("b", IrType.Array(IrType.U8))), new IrLocalRef(new("i", IrType.I32)), new IrLocalRef(new("v", IrType.U16))]);
    var asked = new List<IrModule>();
    Assert.That(RuleTarget.Neutral.Legalized(module => {
      asked.Add(module);
      return module;
    }).Has(store), Is.True);
    Assert.That(asked.Single().Functions.Single().Body.Statements.Single(), Is.TypeOf<IrExprStmt>());
    var replaced = RuleTarget.Neutral.Legalized(module => module with {
      Functions = [module.Functions.Single() with { Body = new IrBlock([new IrExprStmt(new IrConst(IrType.I32, 0))]) }]
    });
    Assert.That(replaced.Has(store), Is.False);
  }

  /// <summary>What legalization keeps is native only when the check accepts it, unless the check refuses the module around it anyway.</summary>
  [TestCase(true, true, true)]
  [TestCase(false, true, false)]
  [TestCase(false, false, true)]
  public void TheCheck_DecidesWhatLegalizationKeeps(bool acceptsProbe, bool acceptsEmpty, bool native) {
    var target = RuleTarget.Neutral.Legalized(module => module,
      module => module.Functions.Single().Body.Statements.Count == 0 ? acceptsEmpty : acceptsProbe);
    Assert.That(target.Has(_rotate), Is.EqualTo(native));
  }

  [Test]
  public void TheCheck_IsNotAskedOfWhatLegalizationReplaced() {
    var checks = 0;
    var target = RuleTarget.Neutral.Legalized(Replacing(IrIntrinsicOp.RotateLeft), _ => ++checks > 0);
    Assert.That(target.Has(_rotate), Is.False);
    Assert.That(checks, Is.Zero);
  }

  [Test]
  public void ACheckThatCannotTakeTheProbe_DecidesNothing()
    => Assert.That(RuleTarget.Neutral.Legalized(module => module, _ => throw new NotSupportedException()).Has(_rotate), Is.True);

  [Test]
  public void AnyOtherExpression_IsNative() {
    var target = RuleTarget.Neutral.Legalized(_ => throw new IndexOutOfRangeException());
    Assert.That(target.Has(new IrLocalRef(_x)), Is.True);
    Assert.That(RuleTarget.Describe(new IrLocalRef(_x)), Is.Null);
  }

  [Test]
  public void Describe_NamesTheOperatorAndTheType() {
    Assert.That(RuleTarget.Describe(_rotate), Is.EqualTo("RotateLeft of u32"));
    Assert.That(RuleTarget.Describe(new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(_x), new IrLocalRef(_x))), Is.EqualTo("Multiply of u32"));
  }

  [Test]
  public void Lacks_IsNeverAskedOfANeutralTarget() {
    var context = new RuleContext(Snippet(Rotate).Functions[0], RuleTarget.Neutral);
    Assert.That(context.Lacks("O0100", [], [_rotate]), Is.False);
  }

  [Test]
  public void Lacks_AsksOnlyForWhatTheReplacedCodeDidNotHold() {
    var notes = new List<string>();
    var context = new RuleContext(Snippet(Rotate).Functions[0], RuleTarget.Neutral.Legalized(Replacing(IrIntrinsicOp.RotateLeft))) { Note = notes.Add };
    Assert.That(context.Lacks("O0100", [_rotate], [_rotate]), Is.False);
    Assert.That(context.Lacks("O0100", [], [new IrLocalRef(_x)]), Is.False);
    Assert.That(notes, Is.Empty);
    Assert.That(context.Lacks("O0100", [], [_rotate]), Is.True);
    Assert.That(notes, Is.EqualTo(new[] { "O0100 not applied: the target has no native RotateLeft of u32 ('F')" }));
  }

  [Test]
  public void Lacks_ReportsARemarkWithTheReasonTargetCapability() {
    var remarks = new List<RewriteRemark>();
    var context = new RuleContext(Snippet(Rotate).Functions[0], RuleTarget.Neutral.Legalized(Replacing(IrIntrinsicOp.RotateLeft))) { Remark = remarks.Add };
    context.BeginAttempt(() => "1");
    Assert.That(context.Lacks("O0100", [], [_rotate]), Is.True);
    Assert.That(remarks, Is.EqualTo(new[] { new RefusedRemark("O0100", new("F", "1"), RefusalReason.TargetCapability, "the target has no native RotateLeft of u32 ('F')") }));
    Assert.That(remarks[0].ToString(), Is.EqualTo("O0100 refused (target-capability): 'F' statement 1: the target has no native RotateLeft of u32 ('F')"));
  }

  [Test]
  public void Lacks_DropsTheProofReportOfTheAttempt() {
    var notes = new List<string>();
    var context = new RuleContext(Snippet(Rotate).Functions[0], RuleTarget.Neutral.Legalized(Replacing(IrIntrinsicOp.RotateLeft))) { Note = notes.Add };
    context.Certify("O0100", _rotate, "rotate", "certificate");
    context.Lacks("O0100", [], [_rotate]);
    context.ReportApplication();
    Assert.That(notes, Has.None.Contains("applied: rotate"));
  }

  [Test]
  public void AnExpressionRule_DoesNotProduceAMissingOperation() {
    var source = Snippet(Rotate);
    var result = Optimize(source, RuleTarget.Neutral.Legalized(Replacing(IrIntrinsicOp.RotateLeft)));
    Assert.That(result.Applications, Has.None.Matches<RuleApplication>(application => application.Id == "O0100"));
    Assert.That(result.Notes, Does.Contain("O0100 not applied: the target has no native RotateLeft of u32 ('F')"));
    Assert.That(IrText.Of(result.Module), Is.EqualTo(IrText.Of(source)));
  }

  [Test]
  public void AnExpressionRule_ProducesANativeOperation() {
    var result = Optimize(Snippet(Rotate), RuleTarget.Neutral.Legalized(module => module));
    Assert.That(result.Applications.Select(application => application.Id), Does.Contain("O0100"));
  }

  [Test]
  public void AStatementRule_DoesNotProduceAMissingOperation() {
    var result = Optimize(Snippet(Count), RuleTarget.Neutral.Legalized(Replacing(IrIntrinsicOp.PopCount)));
    Assert.That(result.Applications, Has.None.Matches<RuleApplication>(application => application.Id == "O0101"));
    Assert.That(result.Notes, Has.Some.StartsWith("O0101 not applied: the target has no native PopCount"));
  }

  [Test]
  public void AStatementRule_ProducesANativeOperation() {
    var result = Optimize(Snippet(Count), RuleTarget.Neutral.Legalized(module => module));
    Assert.That(result.Applications.Select(application => application.Id), Does.Contain("O0101"));
  }

  /// <summary>The acceptance scenario: a profile without a native rotate keeps the shifts, one with it rotates.</summary>
  [TestCase("javascript", "es5", false)]
  [TestCase("javascript", "es2022", false)]
  [TestCase("csharp", "net2.0", false)]
  [TestCase("csharp", "netstandard2.0", false)]
  [TestCase("csharp", "netcoreapp3.1", true)]
  [TestCase("csharp", "net10.0", true)]
  public void Translate_AsksTheProfile(string to, string profile, bool native) {
    var (exitCode, text, error) = this.Translate(Rotate, to, "--profile", profile, "--explain-opt");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success), error);
    Assert.That(error.Contains("Snippet.cs: opt O0100 not applied (target-capability): 'F' statement 1: the target has no native RotateLeft of u32 ('F')", StringComparison.Ordinal), Is.EqualTo(!native));
    Assert.That(error.Contains("Snippet.cs: opt O0100 rotate from a shift pair: 'F' statement 1", StringComparison.Ordinal), Is.EqualTo(native));
    Assert.That(text.Contains("<< 8", StringComparison.Ordinal), Is.EqualTo(!native));
  }

  /// <summary>Legalization for Visual Basic for Applications keeps a minimum that its check refuses: the selection stays, and the translation succeeds.</summary>
  [TestCase("visualbasic", false)]
  [TestCase("javascript", true)]
  public void Translate_AsksTheCheckToo(string to, bool native) {
    var (exitCode, _, error) = this.Translate("public static int F(int a, int b) => a < b ? a : b;", to, "--explain-opt");
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success), error);
    Assert.That(error.Contains("Snippet.cs: opt O0120 not applied (target-capability): 'F' statement 1: the target has no native Min of i32 ('F')", StringComparison.Ordinal), Is.EqualTo(!native));
  }

}
