using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Core.Verification.Proofs;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>The steps of the features of O0627 and O0633, which put one comparison in the place of a remainder or of two comparisons (#4627, #4632).</summary>
[Binding]
[Scope(Feature = "O0627 test divisibility by a constant with one multiplication")]
[Scope(Feature = "O0633 test a value against two constant bounds with one unsigned comparison")]
public sealed class CheaperComparisonSteps {

  private IrModule _before = null!;
  private OptimizationResult _after = null!;

  /// <summary>Imports one function; the target is JavaScript, whose table prefers both rewrites.</summary>
  [Given("^the C# function \"(.+)\" for the target JavaScript$")]
  public void Function(string source) => this._before = PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + source));

  [When("^it is optimized with only (O\\d{4}) enabled$")]
  public void Only(string rule) => this.Optimize(id => id != rule);

  [When("^it is optimized with (O\\d{4}) disabled$")]
  public void Without(string rule) => this.Optimize(id => id is "O0627" or "O0633" || id == rule);

  private void Optimize(Func<string, bool> disabled) => this._after = Optimizer.Run(this._before, new OptimizerOptions {
    Prover = new SmtRecognitionProver(), Target = RuleTarget.Neutral with { DivisibilityByProduct = true, RangeByOneComparison = true }, Verify = true,
    Disabled = RuleTable.Default.Ids.Where(disabled).ToHashSet()
  });

  [Then("^the output contains \"([^\"]+)\" and no \"([^\"]+)\"$")]
  public void Contains(string text, string absent) {
    var output = LegalizedJavaScript.Emit(this._after.Module, JavaScriptProfile.Parse("es2022", "esm")).Single().Content;
    Assert.That(output, Does.Contain(text));
    Assert.That(output, Does.Not.Contain(absent));
    Assert.That(IrVerifier.Verify(this._after.Module), Is.Empty);
  }

  [Then("^nothing is rewritten and the report is empty$")]
  public void Unchanged() {
    Assert.That(IrText.Of(this._after.Module), Is.EqualTo(IrText.Of(this._before)));
    Assert.That(this._after.Applications, Is.Empty);
    Assert.That(this._after.Notes, Is.Empty);
  }

  [Then("^nothing is rewritten and the report says \"([^\"]+)\"$")]
  public void Refused(string reason) {
    Assert.That(IrText.Of(this._after.Module), Is.EqualTo(IrText.Of(this._before)));
    Assert.That(this._after.Notes, Has.Some.Contains(reason));
  }

  [Then("^both versions give (\\w+), (\\w+), (\\w+) and (\\w+) for (\\d+), (\\d+), (\\d+) and (\\d+)$")]
  public void Values(string first, string second, string third, string fourth, string a, string b, string c, string d) {
    foreach (var (expected, argument) in new[] { (first, a), (second, b), (third, c), (fourth, d) })
      this.AssertBoth(expected, argument);
  }

  [Then("^both versions give (\\w+) for x = (\\d+), lo = (\\d+), hi = (\\d+)$")]
  public void Value(string expected, string x, string low, string high) => this.AssertBoth(expected, x, low, high);

  private void AssertBoth(string expected, params string[] texts) {
    var function = this._before.Functions.Single(candidate => candidate.Name == "F");
    var arguments = function.Parameters.Zip(texts, (parameter, text) => parameter.Type == IrType.U32 ? (object)uint.Parse(text, CultureInfo.InvariantCulture) : int.Parse(text, CultureInfo.InvariantCulture)).ToArray();
    foreach (var module in new[] { this._before, this._after.Module })
      Assert.That(Convert.ToString(IrInterpreter.Call(module, "F", arguments), CultureInfo.InvariantCulture), Is.EqualTo(expected), string.Join(", ", texts));
  }

}
