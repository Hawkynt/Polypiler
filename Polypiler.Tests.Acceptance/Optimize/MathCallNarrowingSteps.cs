using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>The steps of the feature of O0615, which calls a math function in single precision (#4615).</summary>
[Binding]
[Scope(Feature = "O0615 call the single-precision math function when only a single-precision result is kept")]
public sealed class MathCallNarrowingSteps {

  private IrModule _before = null!;
  private OptimizationResult _after = null!;

  [Given("^the C# function \"(.+)\"$")]
  public void Function(string source) => this._before = PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + source));

  [When("^it is optimized with only O0615 enabled$")]
  public void Only() => this.Optimize(id => id != "O0615");

  [When("^it is optimized with O0615 disabled$")]
  public void Without() => this.Optimize(_ => true);

  private void Optimize(Func<string, bool> disabled) => this._after = Optimizer.Run(this._before, new OptimizerOptions {
    Verify = true, Disabled = RuleTable.Default.Ids.Where(disabled).ToHashSet(), Target = RuleTarget.Neutral with { NarrowMathCalls = true }
  });

  [Then("^the C\\+\\+ output contains \"([^\"]+)\" and no \"([^\"]+)\"$")]
  public void Contains(string text, string absent) {
    var output = CppEmitter.Emit(this._after.Module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    Assert.That(output, Does.Contain(text));
    Assert.That(output, Does.Not.Contain(absent));
  }

  [Then("^both versions give the same bits for (\\S+), (\\S+), (\\S+), (\\S+) and (\\S+)$")]
  public void SameBits(string a, string b, string c, string d, string e) {
    foreach (var x in new[] { a, b, c, d, e }.Select(text => float.Parse(text, CultureInfo.InvariantCulture)))
      Assert.That(Bits(this._after.Module, x), Is.EqualTo(Bits(this._before, x)), x.ToString(CultureInfo.InvariantCulture));
  }

  private static int Bits(IrModule module, float x) => BitConverter.SingleToInt32Bits((float)IrInterpreter.Call(module, "F", [x])!);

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

}
