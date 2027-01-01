using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Features;
using Polypiler.Core.Types.Features;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Objects;

/// <summary>The steps of <c>tests/features/objects/obj-registry.feature</c>: the shared semantic feature registry (#150).</summary>
[Binding, Scope(Feature = "Shared semantic feature registry")]
public sealed class FeatureRegistrySteps {

  private static string Shipped => Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "objects", "features.yaml");

  private string _path = "";
  private DiagnosticBag _bag = new();
  private FeatureRegistry? _registry;
  private Diagnostic? _diagnostic;
  private IrModule? _module;
  private IReadOnlyCollection<string> _used = [];

  /// <summary>Names a registry file of the repository.</summary>
  [Given("^the file \"([^\"]*)\"$")]
  public void TheFile(string path) => this._path = Path.Combine(PrototypeFixture.RepositoryRoot, path);

  /// <summary>Names the fixture that lists a feature twice.</summary>
  [Given("^a registry file that lists \"([^\"]*)\" twice$")]
  public void Twice(string name) {
    this._path = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "objects", "registry", "duplicate-name.yaml");
    Assert.That(File.ReadAllLines(this._path).Count(line => line.Contains($"name: {name},")), Is.EqualTo(2));
  }

  /// <summary>Loads the file named.</summary>
  [When("^the registry is loaded$")]
  public void Load() {
    this._bag = new();
    this._registry = FeatureRegistry.Load(this._path, this._bag);
  }

  /// <summary>The number of features and rows.</summary>
  [Then("^it holds ([0-9]+) features in ([0-9]+) rows$")]
  public void Holds(int features, int rows) {
    Assert.That(this._bag.Items, Is.Empty);
    Assert.That(this._registry!.All, Has.Count.EqualTo(features));
    Assert.That(this._registry.All.Select(feature => feature.Row).Distinct().Count(), Is.EqualTo(rows));
  }

  /// <summary>The row and fallbacks of one feature.</summary>
  [Then("^\"([^\"]*)\" has row \"([^\"]*)\" and fallbacks \"([^\"]*)\"$")]
  public void HasRow(string name, string row, string fallbacks) {
    Assert.That(this._registry!.TryGet(name, out var feature), Is.True);
    Assert.That((feature.Row, string.Join(", ", feature.Fallbacks)), Is.EqualTo((row, fallbacks)));
  }

  /// <summary>The number of features not planned.</summary>
  [Then("^([0-9]+) features have planned false$")]
  public void NotPlanned(int count) => Assert.That(this._registry!.All.Count(feature => !feature.Planned), Is.EqualTo(count));

  /// <summary>Requests the diagnostic of a construct that needs a contract by its name.</summary>
  [When("^a diagnostic is requested for the contract \"([^\"]*)\"$")]
  public void Request(string name) {
    var registry = FeatureRegistry.Load(Shipped, this._bag)!;
    this._diagnostic = registry.NeedsContract(name, new SourceRange("Shape.cs", 1, 1, 1, 6), "class 'Shape'");
  }

  /// <summary>The code and text of the diagnostic.</summary>
  [Then("^error (PLY[0-9]{4}) is reported with the text \"([^\"]*)\"$")]
  public void Reported(string code, string text) {
    Assert.That(this._diagnostic!.Severity, Is.EqualTo(DiagnosticSeverity.Error));
    Assert.That((this._diagnostic.Code, this._diagnostic.Message), Is.EqualTo((code, text)));
  }

  /// <summary>The refusal of the file.</summary>
  [Then("^error (PLY[0-9]{4}) names \"([^\"]*)\"$")]
  public void Names(string code, string text)
    => Assert.That(this._bag.Items.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Is.EqualTo(new[] { (code, $"feature registry '{this._path}': {text}") }));

  /// <summary>Nothing was loaded.</summary>
  [Then("^no registry object is returned$")]
  public void NoRegistry() => Assert.That(this._registry, Is.Null);

  /// <summary>A module of one iterator function, whose only node of the object model is a yield.</summary>
  [Given("^a module whose only object-model opcode is one registered with feature \"([^\"]*)\"$")]
  public void Module(string feature) {
    Assert.That(feature, Is.EqualTo(FeatureNames.Generator));
    var body = new IrBlock([new IrYield(new IrConst(IrType.I32, 1)), new IrYield(new IrConst(IrType.I32, 2))]);
    this._module = new IrModule("M", [new IrFunction("Values", true, IrType.Sequence(IrType.I32, true), [], [], body)]);
  }

  /// <summary>Collects the features the module uses.</summary>
  [When("^FeatureUsage.Collect runs$")]
  public void Collect() => this._used = FeatureUsage.Collect(this._module!);

  /// <summary>The features collected, joined by commas.</summary>
  [Then("^the result is exactly \"([^\"]*)\"$")]
  public void Exactly(string features) => Assert.That(string.Join(", ", this._used), Is.EqualTo(features));

}
