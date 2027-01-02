using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>The steps of the feature of O0613, which compares an integer in the place of its floating-point image (#4613).</summary>
[Binding]
[Scope(Feature = "O0613 compare an integer with an integer threshold instead of its float image with a float constant")]
public sealed class FloatThresholdSteps {

  private IrModule _before = null!;
  private OptimizationResult _after = null!;

  [Given("^the C# function \"(.+)\"$")]
  public void Function(string source) => this._before = PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + source));

  [When("^it is optimized with only O0613 enabled$")]
  public void Only() => this.Optimize(id => id != "O0613");

  [When("^it is optimized with O0613 disabled$")]
  public void Without() => this.Optimize(_ => true);

  private void Optimize(Func<string, bool> disabled) => this._after = Optimizer.Run(this._before, new OptimizerOptions {
    Verify = true, Disabled = RuleTable.Default.Ids.Where(disabled).ToHashSet(), Target = RuleTarget.Neutral with { FloatThresholdBits = 64 }
  });

  [Then("^the report says \"([^\"]+)\" and no floating-point number is left$")]
  public void NoFloat(string detail) {
    Assert.That(this._after.Notes, Has.Some.Contains(detail));
    Assert.That(this._after.Module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(node => node.Type.IsFloat), Is.False);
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

  [Then("^both versions are (true|false) for (-?\\d+) and (-?\\d+)$")]
  public void Values(bool expected, int first, int second) {
    foreach (var module in new[] { this._before, this._after.Module })
      foreach (var number in new[] { first, second })
        Assert.That(IrInterpreter.Call(module, "F", [number]), Is.EqualTo(expected), number.ToString(System.Globalization.CultureInfo.InvariantCulture));
  }

}
