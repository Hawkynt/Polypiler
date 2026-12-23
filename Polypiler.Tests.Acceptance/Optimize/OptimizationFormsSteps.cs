using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>
/// The steps of <c>tests/features/optimize/opt-mem-forms.feature</c> (#1205): the key <c>forms</c> of a
/// cost profile, read by the cost model and checked against <c>spec/optimize/forms.yaml</c>.
/// </summary>
[Binding, Scope(Feature = "Target profiles declare optional forms")]
public sealed class OptimizationFormsSteps {

  private const string Minimal = "profile: p\nunknownTripCount: 16\ndefault: { latency: 2, size: 2 }\nloop: { overhead: 2 }\nsource: { kind: fixture, issue: \"#1205\" }\nsimd:\n  - { width: 128, setup: 4, perBlock: 1 }\n";

  private string _text = "";
  private string _withoutForms = "";
  private CostModel? _model;
  private Diagnostic? _error;

  [Given("^a cost profile that lists \"([^\"]+)\"$")]
  public void Lists(string forms) {
    this._withoutForms = Minimal;
    this._text = Minimal + forms + "\n";
  }

  [Given("^the test profile \"(\\w+)\"$")]
  public void TestProfile(string name)
    => this._text = File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "optimize", "cost", name + ".yaml"));

  [When("^the cost model reads that profile$")]
  public void Reads() {
    try {
      this._model = new(TargetCostProfile.Parse(this._text, "cost.yaml"));
    } catch (CostProfileException exception) {
      this._error = exception.Diagnostic;
    }
  }

  [Then("^the forms \"([^\"]+)\" and \"([^\"]+)\" are available$")]
  public void BothAvailable(string first, string second)
    => Assert.That((this._model!.IsAvailable(first), this._model.IsAvailable(second)), Is.EqualTo((true, true)));

  [Then("^the form \"([^\"]+)\" is not available$")]
  public void NotAvailable(string form) => Assert.That(this._model!.IsAvailable(form), Is.False);

  [Then("^the form \"([^\"]+)\" is available exactly as for the same profile without the forms key$")]
  public void Unchanged(string form) {
    var without = new CostModel(TargetCostProfile.Parse(this._withoutForms, "cost.yaml"));
    Assert.That(this._model!.IsAvailable(form), Is.EqualTo(without.IsAvailable(form)));
  }

  [Then("^(\\d+) of the nine registered forms are available$")]
  public void Count(int count) {
    Assert.That(OptimizationForms.Registered, Has.Count.EqualTo(9));
    Assert.That(OptimizationForms.Registered.Count(form => this._model!.IsAvailable(form.Name)), Is.EqualTo(count));
  }

  [Then("^reading fails with (PLY\\d{4}) whose message contains \"([^\"]+)\"$")]
  public void Fails(string code, string problem) {
    Assert.That(this._model, Is.Null);
    Assert.That((this._error!.Code, this._error.Message), Is.EqualTo((code, this._error.Message)));
    Assert.That(this._error.Message, Does.Contain(problem));
  }

}
