using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Json.Schema;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Licensing;
using Polypiler.Tooling.Sbom;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/infra-sbom.feature</c>. Each scenario's workspace holds a copy of the
/// repository's <c>tooling/licensing</c> and corpus manifest, so the real <c>polypiler-tooling</c> finds the
/// policy and the licence texts there, and the inventory a step names, copied from
/// <c>tests/fixtures/infra/sbom</c>. Every bill is validated against the official CycloneDX 1.6 schema of
/// <c>spec/schemas/third-party/cyclonedx</c>, never compared with a hand-written one.
/// </summary>
[Binding, Scope(Feature = "SBOM and licence/provenance notices")]
public sealed partial class SbomSteps(ScenarioWorkspace workspace, CommandLog log) {

  private static readonly string _root = PrototypeFixture.RepositoryRoot;
  private static readonly string[] _files = [SbomWriter.SbomFile, SbomWriter.NoticesFile, SbomWriter.ProvenanceFile];

  private static readonly Lazy<JsonSchema> _schema = new(() => {
    var folder = Path.Combine(_root, "spec", "schemas", "third-party", "cyclonedx");
    var options = new BuildOptions { SchemaRegistry = new SchemaRegistry() };
    JsonSchema.FromText(File.ReadAllText(Path.Combine(folder, "spdx.schema.json")), options);
    JsonSchema.FromText(File.ReadAllText(Path.Combine(folder, "jsf-0.82.schema.json")), options);
    return JsonSchema.FromText(File.ReadAllText(Path.Combine(folder, "bom-1.6.schema.json")), options);
  });

  private ComponentInventory? _inventory;
  private string _bomFile = "";
  private string _notices = "";
  private JsonObject? _component;
  private ComponentInventory? _single;

  /// <summary>Copies the repository's licensing folder and corpus manifest, and an inventory fixture, into the workspace.</summary>
  private ComponentInventory Inventory(string name) {
    var licensing = Path.Combine(_root, "tooling", "licensing");
    foreach (var file in Directory.EnumerateFiles(licensing, "*", SearchOption.AllDirectories))
      workspace.Copy(file, Path.Combine("tooling", "licensing", Path.GetRelativePath(licensing, file)));
    workspace.Copy(Path.Combine(_root, CorpusManifest.RepositoryPath), CorpusManifest.RepositoryPath);
    workspace.Copy(Path.Combine(_root, "tests", "fixtures", "infra", "sbom", name + ".inventory.json"), name + ".inventory.json");
    return this._inventory = ComponentInventory.Load(workspace.Resolve(name + ".inventory.json"));
  }

  private static JsonObject Bom(string file) => JsonNode.Parse(File.ReadAllText(file))!.AsObject();

  [Given("^the inventory " + StepText.Quoted + " with subject " + StepText.Quoted + " version " + StepText.Quoted + "$")]
  public void InventoryWithSubject(string name, string subject, string version)
    => Assert.That((this.Inventory(name).Subject.Name, this._inventory!.Subject.Version), Is.EqualTo((subject, version)));

  [Given("^a Source component " + StepText.Quoted + " from " + StepText.Quoted + " at commit " + StepText.Quoted + " with licence " + StepText.Quoted + "$")]
  public void SourceComponent(string path, string repository, string commit, string licence) {
    var component = this._inventory!.Components.Single();
    Assert.That((component.Kind, component.Origin, component.Licence), Is.EqualTo((ComponentKind.Source, new ComponentOrigin(repository, commit, path), licence)));
  }

  [Given("^its SHA-256 " + StepText.Quoted + "$")]
  public void ItsSha256(string sha256) => Assert.That(this._inventory!.Components.Single().Sha256, Is.EqualTo(sha256));

  [Given("^the inventory " + StepText.Quoted + "$")]
  public void InventoryOnly(string name) => this.Inventory(name);

  [Then("^" + StepText.Quoted + " validates against the CycloneDX 1.6 JSON schema$")]
  public void Validates(string file) {
    this._bomFile = workspace.Resolve(file);
    var result = _schema.Value.Evaluate(JsonDocument.Parse(File.ReadAllText(this._bomFile)).RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
    Assert.That(result.IsValid, Is.True, string.Join("\n", result.Details?.Where(detail => detail.Errors is not null).SelectMany(detail => detail.Errors!.Select(error => $"{detail.InstanceLocation}: {error.Value}")) ?? []));
  }

  [Then("^its only component has purl " + StepText.Quoted + "$")]
  public void Purl(string purl) {
    this._component = Bom(this._bomFile)["components"]!.AsArray().Single()!.AsObject();
    Assert.That((string?)this._component["purl"], Is.EqualTo(purl));
  }

  [Then("^that component has the licence id " + StepText.Quoted + " and the SHA-256 hash above$")]
  public void LicenceAndHash(string licence) {
    Assert.That((string?)this._component!["licenses"]![0]!["license"]!["id"], Is.EqualTo(licence));
    Assert.That((string?)this._component["hashes"]![0]!["content"], Is.EqualTo(this._inventory!.Components.Single().Sha256));
  }

  [Then("^" + StepText.Quoted + " contains " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void NoticesContain(string file, string first, string second) {
    this._notices = File.ReadAllText(workspace.Resolve(file));
    Assert.That(this._notices, Does.Contain(first).And.Contain(second));
  }

  [Then("^it contains the line " + StepText.Quoted + "$")]
  public void ContainsLine(string line) => Assert.That(this._notices.Split('\n').Select(text => text.Trim()), Does.Contain(line));

  [Then("^" + StepText.Quoted + @" has exactly (\d+) table rows?, for " + StepText.Quoted + "$")]
  public void ProvenanceRows(string file, int count, string path) {
    var rows = File.ReadAllLines(workspace.Resolve(file)).Where(line => line.StartsWith("| ", StringComparison.Ordinal)).Skip(2).ToList();
    Assert.That(rows, Has.Count.EqualTo(count));
    Assert.That(rows[0], Does.StartWith($"| {path} |"));
  }

  [Given("^the inventory " + StepText.Quoted + @" with three components listed in the order " + StepText.Quoted + ", " + StepText.Quoted + ", " + StepText.Quoted + "$")]
  public void Ordered(string name, string first, string second, string third)
    => Assert.That(this.Inventory(name).Components.Select(component => component.Name), Is.EqualTo(new[] { first, second, third }));

  /// <summary>Runs the real command twice; the second time on the inventory with its components reversed.</summary>
  [When("^the SBOM of " + StepText.Quoted + " is generated twice, into " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void Twice(string inventory, string first, string second) {
    log.Add(Toolchain.Tooling(workspace.Path, "sbom", "generate", "--inventory", inventory, "--out", first));
    Assert.That(log.Last.ExitCode, Is.Zero, log.Last.Output);
    var reversed = this._inventory! with { Components = [.. this._inventory!.Components.Reverse()] };
    reversed.Save(workspace.Resolve("reversed.inventory.json"));
    log.Add(Toolchain.Tooling(workspace.Path, "sbom", "generate", "--inventory", "reversed.inventory.json", "--out", second));
    Assert.That(log.Last.ExitCode, Is.Zero, log.Last.Output);
  }

  [Then("^all three files are byte-identical between " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void Identical(string first, string second) {
    foreach (var file in _files)
      Assert.That(File.ReadAllBytes(workspace.Resolve(Path.Combine(second, file))), Is.EqualTo(File.ReadAllBytes(workspace.Resolve(Path.Combine(first, file)))), file);
    this._bomFile = workspace.Resolve(Path.Combine(first, SbomWriter.SbomFile));
  }

  [Then("^the components in " + StepText.Quoted + " appear in the order " + StepText.Quoted + ", " + StepText.Quoted + ", " + StepText.Quoted + "$")]
  public void Order(string file, string first, string second, string third) {
    Assert.That(Path.GetFileName(this._bomFile), Is.EqualTo(file));
    Assert.That(Bom(this._bomFile)["components"]!.AsArray().Select(component => (string?)component!["name"]), Is.EqualTo(new[] { first, second, third }));
  }

  [Given("^a redistributed Helper component with licence " + StepText.Quoted + "$")]
  public void Helper(string licence)
    => this._single = new(new("helper-package", "1.0.0", ComponentKind.Source, "MIT", null, null, true), [new("helper", "1.0.0", ComponentKind.Helper, licence, null, null, true)]);

  /// <summary>Generates in process, with the repository's policy and licence texts.</summary>
  [When("^the SBOM is generated$")]
  public void Generated() {
    var writer = new SbomWriter(LicencePolicy.Load(Path.Combine(_root, LicencePolicy.RepositoryPath)), SbomWriter.Texts(Path.Combine(_root, "tooling", "licensing", "texts")));
    Assert.That(writer.Write(this._single!, workspace.Resolve("out")), Is.Empty);
    this._bomFile = workspace.Resolve(Path.Combine("out", SbomWriter.SbomFile));
    this.Validates(Path.Combine("out", SbomWriter.SbomFile));
  }

  [Then("^that component's licenses entry is (.+)$")]
  public void LicensesEntry(string entry)
    => Assert.That(Bom(this._bomFile)["components"]![0]!["licenses"]![0]!.ToJsonString(), Is.EqualTo(JsonNode.Parse(entry)!.ToJsonString()));

  [Given("^the inventory " + StepText.Quoted + " whose Helper component " + StepText.Quoted + " has an empty licence$")]
  public void EmptyLicence(string name, string helper)
    => Assert.That(this.Inventory(name).Components.Single(component => component.Name == helper) is { Kind: ComponentKind.Helper, Licence: "" }, Is.True);

  [Then("^the directory " + StepText.Quoted + " contains no file$")]
  public void NoFile(string directory) {
    var path = workspace.Resolve(directory);
    Assert.That(Directory.Exists(path) ? Directory.GetFiles(path, "*", SearchOption.AllDirectories) : [], Is.Empty);
  }

  [Given("^the inventory " + StepText.Quoted + " whose subject states " + StepText.Quoted + " and whose redistributed Source component has licence " + StepText.Quoted + "$")]
  public void Stated(string name, string stated, string licence) {
    var inventory = this.Inventory(name);
    Assert.That((inventory.Subject.Licence, inventory.Components.Single() is { Kind: ComponentKind.Source, Redistributed: true } ? inventory.Components[0].Licence : null), Is.EqualTo((stated, licence)));
  }

  /// <summary>
  /// Either <c>subject licence &lt;id&gt;; notices contain "&lt;text&gt;"</c>, or <c>&lt;code&gt; &lt;message part&gt;; the directory "out" is empty</c>.
  /// </summary>
  [Then("^the outcome is \"(.*)\"$")]
  public void Outcome(string outcome) {
    if (SubjectOutcome().Match(outcome) is { Success: true } written) {
      var bom = Bom(workspace.Resolve(Path.Combine("out", SbomWriter.SbomFile)));
      Assert.That((string?)bom["metadata"]!["component"]!["licenses"]![0]!["license"]!["id"], Is.EqualTo(written.Groups["licence"].Value));
      Assert.That(File.ReadAllLines(workspace.Resolve(Path.Combine("out", SbomWriter.NoticesFile))).Select(line => line.Trim()), Does.Contain(written.Groups["text"].Value));
      return;
    }

    var refused = RefusedOutcome().Match(outcome);
    Assert.That(refused.Success, Is.True, $"unknown outcome '{outcome}'");
    Assert.That(log.Last.Stderr, Does.Contain(refused.Groups["code"].Value + ": ").And.Contain(refused.Groups["message"].Value));
    this.NoFile(refused.Groups["directory"].Value);
  }

  [Given("^the inventory " + StepText.Quoted + " with a Model component " + StepText.Quoted + ", licence " + StepText.Quoted + ", Redistributed (true|false)$")]
  public void Model(string name, string model, string licence, bool redistributed)
    => Assert.That(this.Inventory(name).Components.Single(component => component.Kind == ComponentKind.Model) is var found && found.Name == model && found.Licence == licence && found.Redistributed == redistributed, Is.True);

  [Then("^that component has type " + StepText.Quoted + " and the property " + StepText.Quoted + " = " + StepText.Quoted + "$")]
  public void TypeAndProperty(string type, string property, string value) {
    this.Validates(Path.Combine("out", SbomWriter.SbomFile));
    var component = Bom(workspace.Resolve(Path.Combine("out", SbomWriter.SbomFile)))["components"]!.AsArray().Single(entry => (string?)entry!["type"] == type)!.AsObject();
    Assert.That((string?)component["type"], Is.EqualTo(type));
    Assert.That(component["properties"]!.AsArray().Single(entry => (string?)entry!["name"] == property)!["value"]!.GetValue<string>(), Is.EqualTo(value));
  }

  [GeneratedRegex("^subject licence (?<licence>\\S+); notices contain \"(?<text>[^\"]+)\"$")]
  private static partial Regex SubjectOutcome();

  [GeneratedRegex("^(?<code>PLY\\d{4}) (?<message>[^;]+); the directory \"(?<directory>[^\"]+)\" is empty$")]
  private static partial Regex RefusedOutcome();

}
