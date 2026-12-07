using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Tooling.Licensing;
using Polypiler.Tests.Verification.Manifests;
using Polypiler.Tooling.Licensing;
using Polypiler.Tooling.Sbom;

namespace Polypiler.Tests.Tooling.Sbom;

/// <summary>SBOM and licence/provenance notices of generated packages (#46), one case per row of the issue's test design.</summary>
[TestFixture]
public sealed class SbomTests {

  private const string PbCommit = "0d73acbea185a2597357d53f7ce9acb44758ba76";
  private const string ArithSha = "d704c9abf317c777d1da383b8bf80a0075ffd905f0dfceb70b0a47c2242dc359";

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "sbom");
  private static readonly string _cyclonedx = Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "schemas", "third-party", "cyclonedx");
  private static readonly LicencePolicy _policy = LicencePolicy.Load(LicencePolicyTests.Shipped);
  private static readonly IReadOnlyDictionary<string, string> _texts = SbomWriter.Texts(Path.Combine(PrototypeFixture.RepositoryRoot, "tooling", "licensing", "texts"));

  /// <summary>The official CycloneDX 1.6 schema with the two schemas it refers to.</summary>
  private static readonly Lazy<JsonSchema> _bom = new(() => {
    var options = new BuildOptions { SchemaRegistry = new SchemaRegistry() };
    JsonSchema.FromText(File.ReadAllText(Path.Combine(_cyclonedx, "spdx.schema.json")), options);
    JsonSchema.FromText(File.ReadAllText(Path.Combine(_cyclonedx, "jsf-0.82.schema.json")), options);
    return JsonSchema.FromText(File.ReadAllText(Path.Combine(_cyclonedx, "bom-1.6.schema.json")), options);
  });

  private string _directory = "";

  [SetUp]
  public void CreateDirectory() => this._directory = Directory.CreateTempSubdirectory("polypiler-sbom-").FullName;

  [TearDown]
  public void DeleteDirectory() => Directory.Delete(this._directory, true);

  private string Out => Path.Combine(this._directory, "out");

  private static ComponentInventory Fixture(string name) => ComponentInventory.Load(Path.Combine(_fixtures, name + ".inventory.json"));

  private static Component Helper(string name, string licence, bool redistributed = true) => new(name, "1.0.0", ComponentKind.Helper, licence, null, null, redistributed);

  private static Component Source(string path, string licence, string repository = "Hawkynt/PB-Compiler", string? sha256 = null)
    => new(path, PbCommit, ComponentKind.Source, licence, new(repository, PbCommit, path), sha256, true);

  private static ComponentInventory Inventory(string stated, params Component[] components) => new(new("pkg", "1.0.0", ComponentKind.Source, stated, null, null, true), components);

  private IReadOnlyList<Diagnostic> Write(ComponentInventory inventory) => new SbomWriter(_policy, _texts).Write(inventory, this.Out);

  private JsonObject Bom() => JsonNode.Parse(File.ReadAllText(Path.Combine(this.Out, SbomWriter.SbomFile)))!.AsObject();

  private string Read(string file) => File.ReadAllText(Path.Combine(this.Out, file));

  private static string Codes(IEnumerable<Diagnostic> diagnostics) => string.Join(" | ", diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));

  private void AssertValid() {
    var result = _bom.Value.Evaluate(JsonDocument.Parse(this.Read(SbomWriter.SbomFile)).RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
    Assert.That(result.IsValid, Is.True, string.Join("\n", result.Details?.Where(detail => detail.Errors is not null).SelectMany(detail => detail.Errors!.Select(error => $"{detail.InstanceLocation}: {error.Value}")) ?? []));
  }

  private int Run(params string[] args) => this.Run(out _, args);

  private int Run(out string stderr, params string[] args) {
    var error = new StringWriter();
    // From the repository, whose policy, texts and corpus the command finds; every path written is absolute.
    var exit = new SbomCommand(PrototypeFixture.RepositoryRoot).Run(args, new StringWriter(), error);
    stderr = error.ToString();
    return exit;
  }

  // 1 - one pinned source component

  [Test]
  public void APinnedSource_GetsAValidSbomWithItsPurlHashNoticesAndProvenance() {
    Assert.That(this.Write(Fixture("arith")), Is.Empty);
    this.AssertValid();
    var component = this.Bom()["components"]!.AsArray().Single()!.AsObject();

    Assert.That((string?)component["purl"], Is.EqualTo($"pkg:github/hawkynt/pb-compiler@{PbCommit}#tests/ARITH.BAS"));
    Assert.That(component["licenses"]!.ToJsonString(), Is.EqualTo("""[{"license":{"id":"LGPL-3.0-or-later"}}]"""));
    Assert.That(component["hashes"]!.ToJsonString(), Is.EqualTo($$"""[{"alg":"SHA-256","content":"{{ArithSha}}"}]"""));
    Assert.That(component["externalReferences"]!.ToJsonString(), Is.EqualTo("""[{"type":"vcs","url":"https://github.com/Hawkynt/PB-Compiler"}]"""));
    Assert.That((string?)this.Bom()["metadata"]!["component"]!["name"], Is.EqualTo("pb-arith-csharp"));
    var notices = this.Read(SbomWriter.NoticesFile);
    Assert.That(notices, Does.StartWith("This package is licensed under LGPL-3.0-or-later.\n").And.Contain("Hawkynt/PB-Compiler").And.Contain(PbCommit));
    Assert.That(notices.Split('\n').Select(line => line.Trim()), Does.Contain("GNU LESSER GENERAL PUBLIC LICENSE"));
    var provenance = this.Read(SbomWriter.ProvenanceFile).Split('\n');
    Assert.That(provenance.Where(line => line.StartsWith("| tests/", StringComparison.Ordinal)), Is.EqualTo(new[] { $"| tests/ARITH.BAS | Hawkynt/PB-Compiler | {PbCommit} | {ArithSha} | LGPL-3.0-or-later |" }));
    Assert.That(provenance.Last(line => line.Length > 0), Is.EqualTo("This package is licensed under LGPL-3.0-or-later."));
  }

  [Test]
  public void TheBillOfMaterials_HasTheShapeOfTheSpecification() {
    this.Write(Fixture("arith"));
    var bom = this.Bom();

    Assert.That(((string?)bom["bomFormat"], (string?)bom["specVersion"], (int?)bom["version"]), Is.EqualTo(("CycloneDX", "1.6", 1)));
    Assert.That((string?)bom["serialNumber"], Does.Match("^urn:uuid:[0-9a-f]{8}-[0-9a-f]{4}-5[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$"));
    Assert.That(bom["metadata"]!.AsObject().ContainsKey("timestamp"), Is.False);
    Assert.That((string?)bom["metadata"]!["tools"]!["components"]![0]!["name"], Is.EqualTo(ProductInfo.Name));
    Assert.That(this.Read(SbomWriter.SbomFile), Does.EndWith("}\n").And.Not.Contain("\r"));
  }

  // 2 - an inventory from a manifest

  [Test]
  public void AManifest_GivesItsInputsHelpersAndNativeDependencies() {
    var manifest = ManifestFixtures.Minimal with {
      Inputs = [new("../src/ARITH.BAS", ArithSha, new("Hawkynt/PB-Compiler", PbCommit, "tests/ARITH.BAS")), new("local.cs", ArithSha, null)],
      Helpers = [new("Polypiler.Helpers.Clz", "MIT", "polypiler", 1, 1, [])],
      NativeDependencies = [new("libm", "6", "LGPL-2.1-or-later")],
      Licensing = new("LGPL-3.0-or-later", [], [])
    };
    var inventory = ComponentInventory.FromManifest(manifest, "pkg", input => input.Provenance is null ? "MIT" : "LGPL-3.0-or-later");

    Assert.That(inventory.Subject, Is.EqualTo(new Component("pkg", "0.1.0", ComponentKind.Source, "LGPL-3.0-or-later", null, null, true)));
    Assert.That(inventory.Components, Is.EqualTo(new[] {
      new Component("tests/ARITH.BAS", PbCommit, ComponentKind.Source, "LGPL-3.0-or-later", new("Hawkynt/PB-Compiler", PbCommit, "tests/ARITH.BAS"), ArithSha, true),
      new Component("local.cs", "0.1.0", ComponentKind.Source, "MIT", null, ArithSha, true),
      new Component("Polypiler.Helpers.Clz", "0.1.0", ComponentKind.Helper, "MIT", null, null, true),
      new Component("libm", "6", ComponentKind.NativeLibrary, "LGPL-2.1-or-later", null, null, false)
    }));
    Assert.That(() => ComponentInventory.FromManifest(null!, "p", _ => ""), Throws.ArgumentNullException);
    Assert.That(() => ComponentInventory.FromManifest(manifest, " ", _ => ""), Throws.ArgumentException);
    Assert.That(() => ComponentInventory.FromManifest(manifest, "p", null!), Throws.ArgumentNullException);
  }

  // 3, 4, 5, 6, 9 - kinds, licences, origins, redistribution, hashes

  [Test]
  public void EachKind_HasItsCycloneDxType() {
    var inventory = Inventory("MIT", Source("a.c", "MIT"), Helper("b", "MIT"), new("c", "1", ComponentKind.NativeLibrary, "MIT", null, null, true),
      new("d", "1", ComponentKind.Model, "MIT", null, null, true), new("e", "1", ComponentKind.Tool, "MIT", null, null, true));

    Assert.That(this.Write(inventory), Is.Empty);
    this.AssertValid();
    Assert.That(this.Bom()["components"]!.AsArray().Select(component => (string?)component!["type"]), Is.EqualTo(new[] { "file", "library", "library", "machine-learning-model", "application" }));
  }

  [Test]
  public void OneIdentifier_IsAnId_AndAnExpression_IsAnExpression() {
    Assert.That(this.Write(Fixture("dual")), Is.Empty);
    this.AssertValid();
    var licences = this.Bom()["components"]!.AsArray().ToDictionary(component => (string)component!["name"]!, component => component!["licenses"]!.ToJsonString());

    Assert.That(licences["alpha"], Is.EqualTo("""[{"expression":"MIT OR Apache-2.0"}]"""));
    Assert.That(licences["mid"], Is.EqualTo("""[{"license":{"id":"Apache-2.0"}}]"""));
    Assert.That(this.Bom()["metadata"]!["component"]!["licenses"]!.ToJsonString(), Is.EqualTo("""[{"expression":"Apache-2.0 AND MIT"}]"""));
  }

  [Test]
  public void AComponentWithoutOriginOrHash_HasNoPurlNoReferenceAndNoHash() {
    Assert.That(this.Write(Inventory("MIT", Helper("h", "MIT"))), Is.Empty);
    this.AssertValid();
    var component = this.Bom()["components"]![0]!.AsObject();

    Assert.That(component.Select(member => member.Key), Is.EqualTo(new[] { "type", "bom-ref", "name", "version", "licenses", "properties" }));
    Assert.That((string?)component["bom-ref"], Is.EqualTo("h@1.0.0"));
  }

  [Test]
  public void AReferencedComponent_IsListedButNotGated() {
    var inventory = Inventory("MIT", Helper("shipped", "MIT"), new("libgpl", "2", ComponentKind.NativeLibrary, "GPL-2.0-only", null, null, false), new("weights", "1", ComponentKind.Model, "NOASSERTION", null, null, false),
      new("vendor/x.h", PbCommit, ComponentKind.Source, "BSD-3-Clause", new("Example/headers", PbCommit, "vendor/x.h"), null, false));

    Assert.That(this.Write(inventory), Is.Empty);
    this.AssertValid();
    var components = this.Bom()["components"]!.AsArray();
    Assert.That(components.Select(component => (string?)component!["properties"]![0]!["value"]), Is.EqualTo(new[] { "false", "true", "false", "false" }));
    Assert.That(components[3]!["licenses"]!.ToJsonString(), Is.EqualTo("""[{"license":{"name":"NOASSERTION"}}]"""));
    Assert.That((string?)this.Bom()["metadata"]!["component"]!["licenses"]![0]!["license"]!["id"], Is.EqualTo("MIT"), "a referenced GPL library does not enter the effective licence");
    Assert.That(this.Read(SbomWriter.NoticesFile), Does.Contain("- libgpl 2 (referenced, not redistributed)").And.Contain($"- `vendor/x.h` at commit {PbCommit} (referenced, not redistributed)").And.Contain("## GPL-2.0-only"));
  }

  // 7 - one repository and licence, two files

  [Test]
  public void TwoFilesOfOneRepositoryAndLicence_ShareASection_AndTheTextAppearsOnce() {
    Assert.That(this.Write(Inventory("LGPL-3.0-or-later", Source("tests/A.BAS", "LGPL-3.0-or-later"), Source("tests/B.BAS", "LGPL-3.0-or-later"))), Is.Empty);
    var notices = this.Read(SbomWriter.NoticesFile);

    Assert.That(notices.Split('\n').Count(line => line.StartsWith("## Hawkynt/PB-Compiler", StringComparison.Ordinal)), Is.EqualTo(1));
    Assert.That(notices, Does.Contain("- `tests/A.BAS`").And.Contain("- `tests/B.BAS`"));
    Assert.That(notices.Split('\n').Count(line => line == "## LGPL-3.0-or-later"), Is.EqualTo(1));
    Assert.That(this.Read(SbomWriter.ProvenanceFile).Split('\n').Count(line => line.StartsWith("| tests/", StringComparison.Ordinal)), Is.EqualTo(2));
  }

  // 8 - no components

  [Test]
  public void AnEmptyInventory_IsAValidSbomWithoutComponents() {
    Assert.That(this.Write(Fixture("empty")), Is.Empty);
    this.AssertValid();

    Assert.That(this.Bom()["components"]!.AsArray(), Is.Empty);
    Assert.That(this.Read(SbomWriter.NoticesFile), Does.Contain("no third-party components"));
    Assert.That(this.Write(Inventory("MIT OR", [])).Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0037" }));
  }

  // 10 - package URLs, and the serial number

  [Test]
  public void APackageUrl_LowerCasesTheOwnerAndNameAndEncodesThePath() {
    Assert.That(PackageUrl.Of(new("Hawkynt/X", "abc", "dir/a b#c.js")), Is.EqualTo("pkg:github/hawkynt/x@abc#dir/a%20b%23c.js"));
    Assert.That(PackageUrl.Repository(new("Hawkynt/X", "abc", "a")), Is.EqualTo("https://github.com/Hawkynt/X"));
    Assert.That(() => PackageUrl.Of(null!), Throws.ArgumentNullException);
    Assert.That(() => PackageUrl.Repository(null!), Throws.ArgumentNullException);
    Assert.That(() => PackageUrl.NameBased(Guid.Empty, null!), Throws.ArgumentNullException);
  }

  [Test]
  public void AVersionFiveUuid_IsTheOneOfRfc9562() {
    // Python's uuid.uuid5(uuid.NAMESPACE_DNS, "python.org") and uuid5(NAMESPACE_URL, "https://example.org/").
    Assert.That(PackageUrl.NameBased(new Guid("6ba7b810-9dad-11d1-80b4-00c04fd430c8"), "python.org"), Is.EqualTo(new Guid("886313e1-3b8a-5372-9b90-0c9aee199e5d")));
    Assert.That(PackageUrl.NameBased(PackageUrl.SerialNamespace, "https://example.org/").ToString("D")[14], Is.EqualTo('5'));
  }

  // 11 - determinism

  [Test]
  public void TheOrderOfTheInventory_ChangesNoByte() {
    var dual = Fixture("dual");
    var writer = new SbomWriter(_policy, _texts);
    var first = Path.Combine(this._directory, "out1");
    var second = Path.Combine(this._directory, "out2");
    writer.Write(dual, first);
    writer.Write(dual with { Components = [.. dual.Components.Reverse()] }, second);

    foreach (var file in new[] { SbomWriter.SbomFile, SbomWriter.NoticesFile, SbomWriter.ProvenanceFile })
      Assert.That(File.ReadAllBytes(Path.Combine(second, file)), Is.EqualTo(File.ReadAllBytes(Path.Combine(first, file))), file);
    Assert.That(JsonNode.Parse(File.ReadAllText(Path.Combine(first, SbomWriter.SbomFile)))!["components"]!.AsArray().Select(component => (string?)component!["name"]), Is.EqualTo(new[] { "alpha", "mid", "zeta" }));
  }

  // 12 - 15, 20 - 22 - the gate and the effective licence

  [TestCase("", "PLY0037: SBOM component 'mystery' lacks a licence")]
  [TestCase("MIT OR", "PLY0037: SBOM component 'mystery' lacks a licence")]
  [TestCase("NOASSERTION", "PLY0037: SBOM component 'mystery' lacks a licence")]
  [TestCase("AGPL-3.0-only", "PLY0024: SBOM component 'mystery': licence 'AGPL-3.0-only' is denied for distribution")]
  [TestCase("GPL-2.0-only", "PLY0024: SBOM component 'mystery': licence 'GPL-2.0-only' is denied for distribution")]
  [TestCase("Proprietary-Foo", "PLY0024: SBOM component 'mystery': licence 'Proprietary-Foo' is denied for distribution")]
  public void AShippedComponentWithoutAnAllowedLicence_BlocksTheSbom(string licence, string expected) {
    Assert.That(Codes(this.Write(Inventory("MIT", Helper("fine", "MIT"), Helper("mystery", licence)))), Is.EqualTo(expected));
    Assert.That(Directory.Exists(this.Out), Is.False);
  }

  [Test]
  public void AReferencedComponent_StillNeedsALicenceThatParses() {
    Assert.That(Codes(this.Write(Inventory("MIT", Helper("fine", "MIT"), Helper("odd", "MIT OR", false)))), Is.EqualTo("PLY0037: SBOM component 'odd' lacks a licence"));
  }

  [TestCase("MIT", "MIT", "Zlib", "MIT AND Zlib")]
  [TestCase("LGPL-3.0-or-later", "MIT", "LGPL-2.1-or-later", "LGPL-3.0-or-later")]
  [TestCase("GPL-3.0-or-later", "MIT", "GPL-3.0-only", "GPL-3.0-or-later")]
  public void ThePackagesLicence_IsTheEffectiveLicence(string stated, string first, string second, string effective) {
    Assert.That(this.Write(Inventory(stated, Helper("a", first), Helper("b", second))), Is.Empty);

    Assert.That(this.Bom()["metadata"]!["component"]!["licenses"]!.ToJsonString(), Does.Contain(effective));
    Assert.That(this.Read(SbomWriter.NoticesFile), Does.StartWith($"This package is licensed under {effective}."));
    Assert.That(this.Read(SbomWriter.ProvenanceFile), Does.EndWith($"This package is licensed under {effective}.\n"));
  }

  [Test]
  public void AGplSource_MakesTheGplPackageAndItsText_AndAnUnderstatementIsRefused() {
    Assert.That(this.Write(Fixture("gpl")), Is.Empty);
    Assert.That(this.Read(SbomWriter.NoticesFile).Split('\n').Select(line => line.Trim()), Does.Contain("GNU GENERAL PUBLIC LICENSE"));
    Directory.Delete(this.Out, true);

    Assert.That(Codes(this.Write(Fixture("gpl-under"))), Does.StartWith("PLY0024: 'gpl-under': output licence 'LGPL-3.0-or-later' understates the effective licence 'GPL-3.0-or-later'"));
    Assert.That(Directory.Exists(this.Out), Is.False);
  }

  // 17, 18 - writing

  [Test]
  public void AnOutputThatIsAFile_IsPly0005() {
    File.WriteAllText(this.Out, "x");

    Assert.That(Codes(this.Write(Fixture("arith"))), Does.StartWith("PLY0005: output path '").And.Contain("cannot be created: it is a file"));
  }

  [Test]
  public void AFailureAfterTheFirstFile_LeavesNoFile() {
    var calls = 0;
    var writer = new SbomWriter(_policy, _texts) {
      WriteFile = (path, text) => {
        if (++calls == 2)
          throw new IOException("disk full");
        File.WriteAllText(path, text);
      }
    };

    Assert.That(Codes(writer.Write(Fixture("arith"), this.Out)), Does.Contain("disk full"));
    Assert.That(Directory.GetFiles(this.Out), Is.Empty);
  }

  [Test]
  public void ALicenceWithoutAReferenceText_PointsToTheSpdxList() {
    Assert.That(this.Write(Inventory("MIT AND PSF-2.0", Helper("a", "MIT"), Helper("b", "PSF-2.0"))), Is.Empty);

    Assert.That(this.Read(SbomWriter.NoticesFile), Does.Contain("The full text of PSF-2.0 is at https://spdx.org/licenses/PSF-2.0.html."));
    Assert.That(SbomWriter.Texts(Path.Combine(this._directory, "none")), Is.Empty);
    Assert.That(SbomWriter.Texts(Path.Combine(PrototypeFixture.RepositoryRoot, "tooling", "licensing", "texts"))["LGPL-3.0-only"], Does.Contain("GNU LESSER GENERAL PUBLIC LICENSE"));
  }

  [Test]
  public void ATextWithAFence_IsFencedWithTildes() {
    var texts = new Dictionary<string, string>(StringComparer.Ordinal) { ["MIT"] = "a\n```\nb\n" };
    new SbomWriter(_policy, texts).Write(Inventory("MIT", Helper("a", "MIT")), this.Out);

    Assert.That(this.Read(SbomWriter.NoticesFile), Does.Contain("~~~~text\na\n```\nb\n~~~~"));
  }

  // The inventory file

  [Test]
  public void AnInventory_SurvivesItsFile() {
    var inventory = Inventory("MIT", Source("a.c", "MIT", sha256: ArithSha), Helper("h", "MIT", false));
    var path = Path.Combine(this._directory, "i.json");
    inventory.Save(path);

    Assert.That(ComponentInventory.Load(path), Is.EqualTo(inventory).Using<ComponentInventory>((a, b) => a.Subject == b.Subject && a.Components.SequenceEqual(b.Components)));
    Assert.That(File.ReadAllText(path), Does.Contain("\"kind\": \"helper\"").And.EndWith("}\n"));
  }

  [TestCase("not json", "not JSON")]
  [TestCase("[]", "expected an object")]
  [TestCase("""{"subject": 1, "components": []}""", "subject: expected an object")]
  [TestCase("""{"subject": {"name": "s", "version": "1", "kind": "nope", "licence": "MIT", "origin": null, "sha256": null, "redistributed": true}, "components": []}""", "unknown kind 'nope'")]
  [TestCase("""{"subject": {"name": "s", "version": "1", "kind": "source", "licence": "MIT", "origin": 3, "sha256": null, "redistributed": true}, "components": []}""", "'origin' must be an object or null")]
  [TestCase("""{"subject": {"name": "s", "version": "1", "kind": "source", "licence": "MIT", "origin": {"repository": "flat", "commit": "c", "path": "p"}, "sha256": null, "redistributed": true}, "components": []}""", "is not 'owner/name'")]
  [TestCase("""{"subject": {"name": "s", "version": "1", "kind": "source", "licence": "MIT", "origin": null, "sha256": null, "redistributed": "yes"}, "components": []}""", "'redistributed' must be true or false")]
  [TestCase("""{"subject": {"name": 1, "version": "1", "kind": "source", "licence": "MIT", "origin": null, "sha256": null, "redistributed": true}, "components": []}""", "'name' must be a string")]
  [TestCase("""{"subject": {"name": "s", "version": "1", "kind": "source", "licence": null, "origin": null, "sha256": null, "redistributed": true}, "components": [{"name": "a", "version": "1", "kind": "tool", "licence": "MIT", "origin": null, "sha256": null, "redistributed": true}, {"name": "a", "version": "1", "kind": "tool", "licence": "MIT", "origin": null, "sha256": null, "redistributed": true}]}""", "two components are 'a@1'")]
  public void AnInvalidInventory_IsRefused(string text, string message) {
    Assert.That(() => ComponentInventory.Parse(text), Throws.InstanceOf<InvalidDataException>().With.Message.Contain(message));
  }

  [Test]
  public void TheEightFixtures_LoadAndAreWhatTheirNamesSay() {
    Assert.That(Directory.GetFiles(_fixtures, "*.inventory.json").Select(Path.GetFileName), Is.EquivalentTo(new[] { "arith", "dual", "gpl", "gpl-under", "no-licence", "denied", "model", "empty" }.Select(name => name + ".inventory.json")));
    Assert.That(Fixture("no-licence").Components.Single(component => component.Name == "mystery-helper").Licence, Is.Empty);
    Assert.That(Fixture("model").Components.Single(component => component.Kind == ComponentKind.Model), Is.EqualTo(new Component("interp.param", "4.6", ComponentKind.Model, "NOASSERTION", null, null, false)));
  }

  // The command: 16, 17, 19 and the rest of its arguments

  [Test]
  public void TheCommand_WritesTheFilesOfAnInventory() {
    Assert.That(this.Run("generate", "--inventory", Path.Combine(_fixtures, "arith.inventory.json"), "--out", this.Out), Is.Zero);
    Assert.That(Directory.GetFiles(this.Out).Select(Path.GetFileName).Order(StringComparer.Ordinal), Is.EqualTo(new[] { "PROVENANCE.md", "THIRD_PARTY_NOTICES.md", "sbom.cdx.json" }));
  }

  [Test]
  public void TheCommand_ReportsTheGateWithExitEight() {
    Assert.That(this.Run(out var stderr, "generate", "--inventory", Path.Combine(_fixtures, "no-licence.inventory.json"), "--out", this.Out), Is.EqualTo(8));
    Assert.That(stderr, Does.Contain("PLY0037: SBOM component 'mystery-helper' lacks a licence"));
    Assert.That(Directory.Exists(this.Out), Is.False);
  }

  [Test]
  public void TheCommand_WritesTheFilesOfAManifest() {
    var package = Path.Combine(this._directory, "pkg-lgpl");
    LicenceEffectTrees.Package("pkg-lgpl", package);
    var policy = LicencePolicyTests.Shipped;

    Assert.That(this.Run(out var stderr, "generate", "--manifest", Path.Combine(package, Manifest.FileName), "--out", this.Out, "--policy", policy), Is.Zero, stderr);
    Assert.That((string?)this.Bom()["metadata"]!["component"]!["name"], Is.EqualTo("pkg-lgpl"));
    Assert.That((string?)this.Bom()["components"]![0]!["licenses"]![0]!["license"]!["id"], Is.EqualTo("LGPL-3.0-or-later"));
  }

  [Test]
  public void TheCommand_DetectsTheLicenceOfALocalInput_AndReportsOneItCannot() {
    var gpl = Path.Combine(this._directory, "pkg-gpl");
    LicenceEffectTrees.Package("pkg-gpl", gpl);
    Assert.That(this.Run(out var stderr, "generate", "--manifest", Path.Combine(gpl, Manifest.FileName), "--out", this.Out, "--policy", LicencePolicyTests.Shipped), Is.Zero, stderr);
    Assert.That((string?)this.Bom()["metadata"]!["component"]!["licenses"]![0]!["license"]!["id"], Is.EqualTo("GPL-3.0-or-later"));

    var unknown = Path.Combine(this._directory, "pkg-unknown");
    Directory.CreateDirectory(Path.Combine(unknown, ".git"));
    File.WriteAllText(Path.Combine(unknown, "x.c"), "int x;\n");
    LicenceEffectTrees.Write(unknown, "MIT", [LicenceEffectTrees.Local(unknown, "x.c")], []);
    Assert.That(this.Run(out stderr, "generate", "--manifest", Path.Combine(unknown, Manifest.FileName), "--out", Path.Combine(this._directory, "out2"), "--policy", LicencePolicyTests.Shipped), Is.EqualTo(8));
    Assert.That(stderr, Does.Contain("PLY0029: 'x.c': no licence could be determined"));
  }

  [Test]
  public void OutsideARepository_ThePolicyIsNamedAndNoCorpusIsRead() {
    var gpl = Path.Combine(this._directory, "pkg-gpl");
    LicenceEffectTrees.Package("pkg-gpl", gpl);
    var error = new StringWriter();
    var exit = new SbomCommand(this._directory).Run(["generate", "--manifest", Path.Combine(gpl, Manifest.FileName), "--out", "out", "--policy", LicencePolicyTests.Shipped], new StringWriter(), error);

    Assert.That(exit, Is.Zero, error.ToString());
    Assert.That(File.Exists(Path.Combine(this.Out, SbomWriter.SbomFile)), Is.True);
    Assert.That(new SbomCommand().Run(["make"], TextWriter.Null, TextWriter.Null), Is.EqualTo(2));
  }

  [Test]
  public void AnInvalidManifest_IsPly0053() {
    var manifest = Path.Combine(this._directory, Manifest.FileName);
    File.WriteAllText(manifest, "{\"compiler\":");

    Assert.That(this.Run(out var stderr, "generate", "--manifest", manifest, "--out", this.Out), Is.EqualTo(1));
    Assert.That(stderr, Does.Contain("PLY0053"));
  }

  [Test]
  public void AnOutputThatIsAFile_IsExitOne() {
    File.WriteAllText(this.Out, "x");

    Assert.That(this.Run(out var stderr, "generate", "--inventory", Path.Combine(_fixtures, "arith.inventory.json"), "--out", this.Out), Is.EqualTo(1));
    Assert.That(stderr, Does.Contain("PLY0005"));
  }

  [Test]
  public void BothSources_AreExclusive() {
    Assert.That(this.Run(out var stderr, "generate", "--manifest", "m.json", "--inventory", "i.json", "--out", this.Out), Is.EqualTo(2));
    Assert.That(stderr, Does.Contain("PLY0011: options '--manifest' and '--inventory' cannot be combined"));
  }

  [TestCase(new string[0], "sbom needs 'generate'")]
  [TestCase(new[] { "make" }, "unknown sbom command 'make'")]
  [TestCase(new[] { "generate", "--bogus", "x" }, "unknown option '--bogus'")]
  [TestCase(new[] { "generate", "--out" }, "option '--out' requires a value")]
  [TestCase(new[] { "generate", "--out", "a", "--out", "b" }, "option '--out' is given more than once")]
  [TestCase(new[] { "generate", "--out", "a" }, "needs '--manifest <file>' or '--inventory <file>'")]
  [TestCase(new[] { "generate", "--inventory", "i.json" }, "needs '--out <dir>'")]
  public void AWrongCommandLine_IsAUsageError(string[] args, string message) {
    Assert.That(this.Run(out var stderr, args), Is.EqualTo(2));
    Assert.That(stderr, Does.Contain(message));
  }

  [Test]
  public void AnUnreadableInventoryOrPolicy_IsReported() {
    Assert.That(this.Run(out var stderr, "generate", "--inventory", "missing.json", "--out", this.Out), Is.Not.Zero);
    Assert.That(stderr, Does.Contain("inventory 'missing.json' cannot be read"));
    Assert.That(this.Run(out stderr, "generate", "--inventory", "missing.json", "--out", this.Out, "--policy", "nope.yaml"), Is.Not.Zero);
    Assert.That(stderr, Does.Contain("PLY0026"));
  }

  [Test]
  public void NullArguments_AreRefused() {
    var writer = new SbomWriter(_policy, _texts);
    Assert.That(() => new SbomWriter(null!, _texts), Throws.ArgumentNullException);
    Assert.That(() => new SbomWriter(_policy, null!), Throws.ArgumentNullException);
    Assert.That(() => writer.Write(null!, "x"), Throws.ArgumentNullException);
    Assert.That(() => writer.Write(Fixture("arith"), null!), Throws.ArgumentNullException);
    Assert.That(() => writer.Render(null!, new DiagnosticBag()), Throws.ArgumentNullException);
    Assert.That(() => writer.Render(Fixture("arith"), null!), Throws.ArgumentNullException);
    Assert.That(() => SbomWriter.Texts(null!), Throws.ArgumentNullException);
    Assert.That(() => ComponentInventory.Load(null!), Throws.ArgumentNullException);
    Assert.That(() => ComponentInventory.Parse(null!), Throws.ArgumentNullException);
    Assert.That(() => Fixture("arith").Save(null!), Throws.ArgumentNullException);
    Assert.That(() => new SbomCommand(this._directory).Run(null!, TextWriter.Null, TextWriter.Null), Throws.ArgumentNullException);
    Assert.That(() => new SbomCommand(this._directory).Run([], null!, TextWriter.Null), Throws.ArgumentNullException);
    Assert.That(() => new SbomCommand(this._directory).Run([], TextWriter.Null, null!), Throws.ArgumentNullException);
    Assert.That(new ComponentOrigin("Hawkynt/PB-Compiler", "c", "p") is { Owner: "Hawkynt", Name: "PB-Compiler" }, Is.True);
  }

}
