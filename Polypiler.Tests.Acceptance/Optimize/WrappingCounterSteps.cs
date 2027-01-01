using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>The steps of the feature of O0625, which advances a ring index by a comparison (#4625).</summary>
[Binding]
[Scope(Feature = "O0625 advance a ring index with a comparison instead of a remainder")]
public sealed class WrappingCounterSteps {

  private IrModule _before = null!;
  private OptimizationResult _after = null!;

  [Given("^the C# function \"(.+)\"$")]
  public void Function(string source) => this._before = PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + source));

  [When("^it is optimized with only O0625 enabled$")]
  public void Only() => this.Optimize(id => id != "O0625");

  [When("^it is optimized with O0625 disabled$")]
  public void Without() => this.Optimize(_ => true);

  private void Optimize(Func<string, bool> disabled) => this._after = Optimizer.Run(this._before, new OptimizerOptions {
    Verify = true, Disabled = RuleTable.Default.Ids.Where(disabled).ToHashSet(), Target = RuleTarget.Neutral with { WrapByComparisonBits = 64 }
  });

  [Then("^the output has no remainder$")]
  public void NoRemainder() => Assert.That(this._after.Module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrBinary>()
    .Any(binary => binary.Op == IrBinaryOp.Remainder), Is.False, string.Join("; ", this._after.Notes));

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

  [Then("^both versions give (-?\\d+) for (-?\\d+) and (-?\\d+)$")]
  public void Values(int expected, int first, int second) {
    foreach (var module in new[] { this._before, this._after.Module })
      Assert.That(IrInterpreter.Call(module, "F", [first, second]), Is.EqualTo(expected));
  }

  [Then("^both versions fail for (-?\\d+) and (-?\\d+)$")]
  public void Fails(int first, int second) {
    foreach (var module in new[] { this._before, this._after.Module })
      Assert.That(() => IrInterpreter.Call(module, "F", [first, second]), Throws.InstanceOf<IrTrapException>());
  }

}
