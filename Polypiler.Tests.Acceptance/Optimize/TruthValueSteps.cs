using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Core.Verification.Proofs;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>The steps of the feature of O0632, which adds a truth value in the place of a choice (#4631).</summary>
[Binding]
[Scope(Feature = "O0632 use a comparison as the number 0 or 1 instead of choosing between two constants")]
public sealed class TruthValueSteps {

  private IrModule _before = null!;
  private OptimizationResult _after = null!;
  private bool _isCpp;

  /// <summary>Imports one function for a target with what its table says of truth values.</summary>
  [Given("^the C# function \"(.+)\" for the target (C\\+\\+|JavaScript)$")]
  public void Function(string source, string target) {
    this._before = PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + source));
    this._isCpp = target == "C++";
  }

  [When("^it is optimized with only O0632 enabled$")]
  public void Only() => this.Optimize(id => id != "O0632");

  [When("^it is optimized with O0632 disabled$")]
  public void Without() => this.Optimize(_ => true);

  private void Optimize(Func<string, bool> disabled) => this._after = Optimizer.Run(this._before, new OptimizerOptions {
    Prover = new SmtRecognitionProver(), Verify = true, Disabled = RuleTable.Default.Ids.Where(disabled).ToHashSet(),
    Target = RuleTarget.Neutral with { TruthValues = this._isCpp ? new(64, false, true) : new(JavaScriptCapabilities.Standard.TruthValueBits, true, true) }
  });

  [Then("^the output contains \"([^\"]+)\" and no \"([^\"]+)\"$")]
  public void Contains(string text, string absent) {
    var output = this._isCpp
      ? CppEmitter.Emit(this._after.Module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content
      : LegalizedJavaScript.Emit(this._after.Module, JavaScriptProfile.Parse("es2022", "esm")).Single().Content;
    var body = output[output.IndexOf(this._isCpp ? " f(" : "function F(", StringComparison.Ordinal)..];
    Assert.That(body, Does.Contain(text));
    Assert.That(body, Does.Not.Contain(absent));
  }

  [Then("^nothing is rewritten and the report is empty$")]
  public void Unchanged() {
    Assert.That(IrText.Of(this._after.Module), Is.EqualTo(IrText.Of(this._before)));
    Assert.That(this._after.Notes, Is.Empty);
  }

  [Then("^nothing is rewritten and the report says \"([^\"]+)\"$")]
  public void Refused(string reason) {
    Assert.That(IrText.Of(this._after.Module), Is.EqualTo(IrText.Of(this._before)));
    Assert.That(this._after.Notes, Has.Some.Contains(reason));
  }

  [Then("^both versions give (\\d+) for the elements (-?\\d+), (-?\\d+), (-?\\d+) and (-?\\d+)$")]
  public void Values(string expected, int a, int b, int c, int d) {
    foreach (var module in new[] { this._before, this._after.Module })
      Assert.That(Convert.ToString(IrInterpreter.Call(module, "F", [new[] { a, b, c, d }]), CultureInfo.InvariantCulture), Is.EqualTo(expected));
  }

}
