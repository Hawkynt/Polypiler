using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Types.Features;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// The shared semantic feature registry (#150): the shipped file against the rows of PRD §30.1
/// transcribed by hand into <c>tests/fixtures/objects/registry/prd-rows.txt</c>, which shares no code
/// with the loader; the rules every file obeys, one invalid fixture per rule; the suggestion of a
/// misspelt name; and the diagnostics frontends request.
/// </summary>
[TestFixture]
public sealed class FeatureRegistryTests {

  internal static string Shipped => Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "objects", "features.yaml");

  internal static string Fixture(string name) => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "objects", "registry", name);

  internal static FeatureRegistry LoadShipped() {
    var bag = new DiagnosticBag();
    var registry = FeatureRegistry.Load(Shipped, bag);
    Assert.That(bag.Items, Is.Empty);
    return registry!;
  }

  private static (FeatureRegistry? Registry, string[] Problems) Read(string yaml) {
    var bag = new DiagnosticBag();
    var registry = FeatureRegistry.Read(yaml, "test.yaml", bag);
    Assert.That(bag.Items.Select(diagnostic => diagnostic.Code), Is.All.EqualTo("PLY0700"));
    return (registry, [.. bag.Items.Select(diagnostic => diagnostic.Message)]);
  }

  private static string Entry(string name, string row = "closures", bool planned = false, string lowering = "null", string fallbacks = "[]")
    => $"  - {{ name: {name}, row: {row}, semantics: [], fallbacks: {fallbacks}, planned: {(planned ? "true" : "false")}, lowering: {lowering} }}\n";

  /// <summary>Test design 1.</summary>
  [Test]
  public void TheShippedFile_HoldsEveryFeatureOfPrdSection30_1() {
    var registry = LoadShipped();
    Assert.Multiple(() => {
      Assert.That(registry.All, Has.Count.EqualTo(47));
      Assert.That(registry.All.Select(feature => feature.Row).Distinct(), Has.Exactly(20).Items);
      Assert.That(registry.All.Count(feature => feature.Planned), Is.EqualTo(30));
      Assert.That(registry.All.Count(feature => !feature.Planned), Is.EqualTo(17));
      Assert.That(registry.All.Select(feature => feature.Name), Is.Ordered.Using((IComparer)StringComparer.Ordinal));
      Assert.That(registry.All.Where(feature => !feature.Planned).Select(feature => feature.LoweringIssue), Is.All.Null);
    });
  }

  /// <summary>The oracle: the row set equals the rows of PRD §30.1 transcribed by hand.</summary>
  [Test]
  public void TheRows_AreThoseOfThePrd() {
    var transcribed = File.ReadAllLines(Fixture("prd-rows.txt")).Where(line => line.Length > 0).ToArray();
    Assert.Multiple(() => {
      Assert.That(transcribed, Has.Length.EqualTo(20));
      Assert.That(LoadShipped().All.Select(feature => feature.Row).Distinct(), Is.EquivalentTo(transcribed));
      Assert.That(FeatureRegistry.Rows, Is.EqualTo(transcribed));
    });
  }

  [Test]
  public void AFeature_CarriesItsRowFallbacksAndLowering() {
    Assert.That(LoadShipped().TryGet("interface-dispatch", out var feature), Is.True);
    Assert.Multiple(() => {
      Assert.That(feature.Row, Is.EqualTo("classes"));
      Assert.That(feature.Fallbacks, Is.EqualTo(new[] { "dispatch-tree", "dispatch-table" }));
      Assert.That(feature.Planned, Is.True);
      Assert.That(feature.LoweringIssue, Is.EqualTo("#473"));
      Assert.That(feature.Semantics, Is.Not.Empty);
    });
  }

  /// <summary>The lowering issue of every planned feature, as #150 lists them.</summary>
  [TestCase("generic-type", "#472")]
  [TestCase("overload-resolution", "#475")]
  [TestCase("operator-overload", "#474")]
  [TestCase("user-conversion", "#474")]
  [TestCase("default-parameters", "#476")]
  [TestCase("variadic-parameters", "#485")]
  [TestCase("class", "#470")]
  [TestCase("abstract-class", "#751")]
  [TestCase("interface-dispatch", "#473")]
  [TestCase("inheritance", "#768")]
  [TestCase("virtual-dispatch", "#768")]
  [TestCase("multiple-inheritance", "#761")]
  [TestCase("virtual-base", "#756")]
  [TestCase("method-resolution-order", "#762")]
  [TestCase("structural-record", "#478")]
  [TestCase("tuple", "#478")]
  [TestCase("tagged-union", "#471")]
  [TestCase("rich-enum", "#471")]
  [TestCase("flags-enum", "#471")]
  [TestCase("pattern-matching", "#477")]
  [TestCase("closure", "#753")]
  [TestCase("static-storage", "#481")]
  [TestCase("exception-hierarchy", "#758")]
  [TestCase("exception-filter", "#758")]
  [TestCase("finally", "#759")]
  [TestCase("resource-scope", "#767")]
  [TestCase("error-resume", "#763")]
  [TestCase("generator", "#760")]
  [TestCase("coroutine", "#754")]
  [TestCase("async-await", "#752")]
  public void APlannedFeature_NamesItsLoweringIssue(string name, string issue) {
    Assert.That(LoadShipped().TryGet(name, out var feature), Is.True);
    Assert.That(feature.LoweringIssue, Is.EqualTo(issue));
  }

  /// <summary>The fallbacks #150 names explicitly.</summary>
  [TestCase("virtual-dispatch", "dispatch-tree, dispatch-table")]
  [TestCase("class", "pointer, pool-handle")]
  [TestCase("tagged-union", "overlay, side-by-side")]
  [TestCase("variadic-parameters", "array, fixed-arity")]
  [TestCase("finally", "inline, dispatch")]
  [TestCase("exception-hierarchy", "status-table, catch-test-rethrow")]
  [TestCase("exception-filter", "status-table, catch-test-rethrow")]
  [TestCase("generic-type", "generic-monomorphization")]
  public void TheFallbacks_AreThoseOfTheLoweringIssue(string name, string fallbacks) {
    Assert.That(LoadShipped().TryGet(name, out var feature), Is.True);
    Assert.That(string.Join(", ", feature.Fallbacks), Is.EqualTo(fallbacks));
  }

  /// <summary>Test design 2: the names the frontends already print.</summary>
  [TestCase("inheritance")]
  [TestCase("interface-dispatch")]
  [TestCase("inner-class")]
  [TestCase("pattern-matching")]
  [TestCase("object-protocol")]
  [TestCase("rich-enum")]
  [TestCase("accessors")]
  [TestCase("tagged-union")]
  [TestCase("generic-type")]
  [TestCase("embedding")]
  [TestCase("dynamic-type")]
  public void ANameTheFrontendsPrint_Resolves(string name) => Assert.That(LoadShipped().TryGet(name, out _), Is.True);

  [TestCase("Closure")]
  [TestCase("closure ")]
  [TestCase("closures")]
  [TestCase("")]
  public void ANameIsExact(string name) => Assert.That(LoadShipped().TryGet(name, out _), Is.False);

  /// <summary>Test design 3 and the scenario's suggestions.</summary>
  [TestCase("closurezz", "closure", TestName = "Distance 2 suggests")]
  [TestCase("closurezzz", null, TestName = "Distance 3 does not")]
  [TestCase("closures", "closure")]
  [TestCase("generic-types", "generic-type")]
  [TestCase("mixins", null)]
  [TestCase("closure", "closure", TestName = "A registered name is its own nearest")]
  [TestCase("tuplex", "tuple")]
  [TestCase("", null)]
  public void Suggest_NamesTheNearestFeatureWithinTwoEdits(string unknown, string? expected) => Assert.That(LoadShipped().Suggest(unknown), Is.EqualTo(expected));

  [Test]
  public void Suggest_BreaksTiesInOrdinalOrder() {
    var (registry, _) = Read("schema: 1\nfeatures:\n" + Entry("ab") + Entry("aa") + Entry("ac"));
    Assert.That(registry!.Suggest("ax"), Is.EqualTo("aa"));
  }

  [TestCase("", "", 0)]
  [TestCase("abc", "", 3)]
  [TestCase("", "abc", 3)]
  [TestCase("kitten", "sitting", 3)]
  [TestCase("flaw", "lawn", 2)]
  [TestCase("same", "same", 0)]
  public void Distance_IsLevenshtein(string first, string second, int distance) => Assert.That(FeatureRegistry.Distance(first, second), Is.EqualTo(distance));

  /// <summary>Test design 5: the edges of the name syntax.</summary>
  [TestCase("a", true)]
  [TestCase("a-1", true)]
  [TestCase("a1-b2-c3", true)]
  [TestCase("-a", false)]
  [TestCase("a--b", false)]
  [TestCase("a-", false)]
  [TestCase("A", false)]
  [TestCase("1a", false)]
  [TestCase("a_b", false)]
  [TestCase("", false)]
  [TestCase(null, false)]
  public void TheNameSyntax_IsKebabCase(string? name, bool valid) {
    Assert.That(FeatureRegistry.IsName(name), Is.EqualTo(valid));
    if (name is null)
      return;

    var (registry, problems) = Read("schema: 1\nfeatures:\n" + Entry($"'{name}'"));
    Assert.That(registry is not null, Is.EqualTo(valid), string.Join("; ", problems));
    if (!valid)
      Assert.That(problems, Is.EqualTo(new[] { $"feature registry 'test.yaml': name '{name}' is not in kebab case" }));
  }

  [Test]
  public void OmittedLists_AreEmpty() {
    var (registry, problems) = Read("schema: 1\nfeatures:\n  - { name: x, row: closures, planned: false }\n");
    Assert.That(problems, Is.Empty);
    Assert.That(registry!.TryGet("x", out var feature), Is.True);
    Assert.Multiple(() => {
      Assert.That(feature.Semantics, Is.Empty);
      Assert.That(feature.Fallbacks, Is.Empty);
      Assert.That(feature.LoweringIssue, Is.Null);
    });
  }

  [Test]
  public void AMissingRowAndOmittedFallbacks_AreRefused()
    => Assert.That(Read("schema: 1\nfeatures:\n  - { name: x, planned: true, lowering: '#1' }\n").Problems, Is.EqualTo(new[] {
      "feature registry 'test.yaml': 'x' has the row '', which is not a row of PRD §30.1",
      "feature registry 'test.yaml': 'x' is planned without fallbacks",
    }));

  [Test]
  public void AMissingName_IsRefused()
    => Assert.That(Read("schema: 1\nfeatures:\n  - { row: closures, planned: false }\n").Problems,
      Is.EqualTo(new[] { "feature registry 'test.yaml': name '' is not in kebab case" }));

  /// <summary>Test design 6 to 9: one invalid fixture per rule.</summary>
  [TestCase("duplicate-name.yaml", "duplicate name 'closure'")]
  [TestCase("name-not-kebab.yaml", "name 'Closure' is not in kebab case")]
  [TestCase("unknown-row.yaml", "'class' has the row 'objects', which is not a row of PRD §30.1")]
  [TestCase("planned-without-lowering.yaml", "'generator' is planned without a lowering issue")]
  [TestCase("planned-without-fallbacks.yaml", "'generator' is planned without fallbacks")]
  public void AFileThatBreaksARule_DoesNotLoad(string fixture, string problem) {
    var bag = new DiagnosticBag();
    var path = Fixture(fixture);
    Assert.Multiple(() => {
      Assert.That(FeatureRegistry.Load(path, bag), Is.Null);
      Assert.That(bag.Items.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Is.EqualTo(new[] { ("PLY0700", $"feature registry '{path}': {problem}") }));
      Assert.That(bag.ExitCode, Is.EqualTo(ExitCode.UsageError));
    });
  }

  [Test]
  public void EveryProblemOfAFile_IsReported() {
    var (registry, problems) = Read("schema: 2\nfeatures:\n" + Entry("x", row: "objects", planned: true) + Entry("x", planned: true));
    Assert.Multiple(() => {
      Assert.That(registry, Is.Null);
      Assert.That(problems, Is.EqualTo(new[] {
        "feature registry 'test.yaml': schema 2 is not 1",
        "feature registry 'test.yaml': 'x' has the row 'objects', which is not a row of PRD §30.1",
        "feature registry 'test.yaml': 'x' is planned without a lowering issue",
        "feature registry 'test.yaml': 'x' is planned without fallbacks",
        "feature registry 'test.yaml': duplicate name 'x'",
        "feature registry 'test.yaml': 'x' is planned without a lowering issue",
        "feature registry 'test.yaml': 'x' is planned without fallbacks",
      }));
    });
  }

  [TestCase("", "the file is empty")]
  [TestCase("# nothing\n", "the file is empty")]
  [TestCase("schema: 1\n", "'features' is missing")]
  [TestCase("schema: 1\nfeatures:\n  - { name: x, row: closures, colour: red }\n", null)]
  [TestCase("schema: 1\nfeatures: [\n", null)]
  [TestCase(": :\n", null)]
  public void TextThatIsNoRegistry_IsRefused(string yaml, string? reason) {
    var (registry, problems) = Read(yaml);
    Assert.Multiple(() => {
      Assert.That(registry, Is.Null);
      Assert.That(problems, Has.Length.EqualTo(1));
      if (reason is not null)
        Assert.That(problems[0], Is.EqualTo("feature registry 'test.yaml': " + reason));
    });
  }

  /// <summary>Test design 9: a path that is no file, and a file that is no YAML, with the reader's message.</summary>
  [Test]
  public void APathThatIsNoReadableFile_IsRefusedWithTheReadersMessage() {
    var bag = new DiagnosticBag();
    var directory = Fixture("");
    Assert.Multiple(() => {
      Assert.That(FeatureRegistry.Load(directory, bag), Is.Null);
      Assert.That(FeatureRegistry.Load(Fixture("no-such-file.yaml"), bag), Is.Null);
      Assert.That(FeatureRegistry.Load(Fixture("not-yaml.yaml"), bag), Is.Null);
      Assert.That(bag.Items.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { "PLY0700", "PLY0700", "PLY0700" }));
      Assert.That(bag.Items[1].Message, Does.Contain("no-such-file.yaml").And.Contain("Could not find file"));
      Assert.That(bag.Items[2].Message, Does.StartWith($"feature registry '{Fixture("not-yaml.yaml")}': ").And.Length.GreaterThan(Fixture("not-yaml.yaml").Length + 22));
    });
  }

  [Test]
  public void NullArguments_AreRefused() {
    var registry = LoadShipped();
    var bag = new DiagnosticBag();
    Assert.Multiple(() => {
      Assert.That(() => FeatureRegistry.Load(null!, bag), Throws.ArgumentNullException);
      Assert.That(() => FeatureRegistry.Load(Shipped, null!), Throws.ArgumentNullException);
      Assert.That(() => FeatureRegistry.Read(null!, "n", bag), Throws.ArgumentNullException);
      Assert.That(() => FeatureRegistry.Read("", null!, bag), Throws.ArgumentNullException);
      Assert.That(() => FeatureRegistry.Read("", "n", null!), Throws.ArgumentNullException);
      Assert.That(() => registry.TryGet(null!, out _), Throws.ArgumentNullException);
      Assert.That(() => registry.Suggest(null!), Throws.ArgumentNullException);
      Assert.That(() => FeatureRegistry.Distance(null!, ""), Throws.ArgumentNullException);
      Assert.That(() => FeatureRegistry.Distance("", null!), Throws.ArgumentNullException);
    });
  }

  /// <summary>The scenario "A misspelt feature name is refused with a suggestion", and the known name.</summary>
  [TestCase("closures", "PLY0701", "unknown object-model feature 'closures'; did you mean 'closure'?")]
  [TestCase("generic-types", "PLY0701", "unknown object-model feature 'generic-types'; did you mean 'generic-type'?")]
  [TestCase("mixins", "PLY0701", "unknown object-model feature 'mixins'")]
  [TestCase("trait-mixin", "PLY0703", "trait 'Shape' needs the object-model contract 'trait-mixin'")]
  public void NeedsContract_NamesTheFeatureOrRefusesTheName(string feature, string code, string message) {
    var at = new SourceRange("Shape.rs", 3, 1, 3, 12);
    var diagnostic = LoadShipped().NeedsContract(feature, at, "trait 'Shape'");
    Assert.Multiple(() => {
      Assert.That(diagnostic.Code, Is.EqualTo(code));
      Assert.That(diagnostic.Message, Is.EqualTo(message));
      Assert.That(diagnostic.Severity, Is.EqualTo(DiagnosticSeverity.Error));
      Assert.That((diagnostic.File, diagnostic.Line, diagnostic.Column), Is.EqualTo(("Shape.rs", 3, 1)));
    });
  }

  [Test]
  public void UnknownFeature_NeedsNoPlace() {
    var diagnostic = LoadShipped().UnknownFeature("closurez");
    Assert.Multiple(() => {
      Assert.That(diagnostic.Message, Is.EqualTo("unknown object-model feature 'closurez'; did you mean 'closure'?"));
      Assert.That(diagnostic.File, Is.Null);
    });
  }

  [Test]
  public void TheFactories_RefuseNulls() {
    var registry = LoadShipped();
    var at = new SourceRange("f", 1, 1, 1, 1);
    Assert.Multiple(() => {
      Assert.That(() => FeatureDiagnostics.NeedsContract(null!, "closure", at, "d"), Throws.ArgumentNullException);
      Assert.That(() => registry.NeedsContract(null!, at, "d"), Throws.ArgumentNullException);
      Assert.That(() => registry.NeedsContract("closure", at, null!), Throws.ArgumentNullException);
      Assert.That(() => FeatureDiagnostics.UnknownFeature(null!, "x"), Throws.ArgumentNullException);
      Assert.That(() => registry.UnknownFeature(null!), Throws.ArgumentNullException);
    });
  }

  /// <summary>The generated constants are the names of the registry, one each, and nothing else.</summary>
  [Test]
  public void FeatureNames_HoldsOneConstantPerFeature() {
    var constants = typeof(FeatureNames).GetFields().Select(field => (string)field.GetRawConstantValue()!).ToArray();
    Assert.That(constants, Is.EquivalentTo(LoadShipped().All.Select(feature => feature.Name)));
  }

}
