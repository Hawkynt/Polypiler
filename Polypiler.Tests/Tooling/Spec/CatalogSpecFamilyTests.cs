using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Licensing;
using Polypiler.Tooling.Spec;
using Polypiler.Tooling.Spec.Families;

namespace Polypiler.Tests.Tooling.Spec;

/// <summary>
/// <see cref="CatalogSpecFamily"/> (#50): the schema <c>spec/schemas/catalog.schema.json</c>, the rules, the
/// seed entry <c>spec/catalog/checksum/adler32.yaml</c> and the fixtures of <c>tests/fixtures/spec/catalog/</c>,
/// each run through the whole engine in a throw-away repository that holds the real schema, the real
/// corpus manifest, the real licence policy and the documents the entry refers to.
/// </summary>
[TestFixture]
public sealed class CatalogSpecFamilyTests {

  private static readonly string _root = PrototypeFixture.RepositoryRoot;

  private static readonly string _fixtures = Path.Combine(_root, "tests", "fixtures", "spec", "catalog");

  private static readonly string _seedPath = Path.Combine(_root, "spec", "catalog", "checksum", "adler32.yaml");

  private static string Seed => File.ReadAllText(_seedPath);

  /// <summary>The test a normative entry names.</summary>
  private const string Feature = "tests/features/infra/spec-catalog.feature";

  private static string Real(string path) => File.ReadAllText(Path.Combine(_root, path));

  /// <summary>A repository with the family's schema, the corpus manifest, the licence policy and the referenced documents.</summary>
  private static SpecRepository Repository(bool corpus = true, bool policy = true) {
    var repository = new SpecRepository();
    repository.Write("spec/schemas/catalog.schema.json", Real("spec/schemas/catalog.schema.json"));
    if (corpus)
      repository.Write(CorpusManifest.RepositoryPath, Real(CorpusManifest.RepositoryPath));
    if (policy) {
      repository.Write(LicencePolicy.RepositoryPath, Real(LicencePolicy.RepositoryPath));
      repository.Write("tooling/licensing/" + LicencePolicy.DecisionsFile, Real("tooling/licensing/" + LicencePolicy.DecisionsFile));
    }
    repository.Write(Feature, "Feature: Schema and validator for spec/catalog/\n");
    repository.Document("languages/javascript/language.yaml", Real("spec/languages/javascript/language.yaml"));
    repository.Document("types/integer/u32.yaml", Real("spec/types/integer/u32.yaml"));
    return repository;
  }

  /// <summary>Entries at their paths, validated for the family.</summary>
  private static string[] Lines(params (string Path, string Text)[] entries) => Lines(Repository(), entries);

  private static string[] Lines(SpecRepository repository, params (string Path, string Text)[] entries) {
    using (repository) {
      foreach (var (path, text) in entries)
        repository.Document(path, text);
      return repository.Lines("catalog");
    }
  }

  /// <summary>One entry at the seed's place.</summary>
  private static string[] Entry(string text) => Lines(("catalog/checksum/adler32.yaml", text));

  /// <summary>The seed with one piece of text replaced.</summary>
  private static string Seeded(string old, string replacement) {
    Assert.That(Seed, Does.Contain(old));
    return Seed.Replace(old, replacement, StringComparison.Ordinal);
  }

  /// <summary>A fixture of <c>invalid/</c>: a file at the seed's place, or a folder as the whole catalogue.</summary>
  private static string[] Fixture(string name) {
    var file = Path.Combine(_fixtures, "invalid", name + ".yaml");
    if (File.Exists(file))
      return Entry(File.ReadAllText(file));

    var folder = Path.Combine(_fixtures, "invalid", name);
    return Lines([.. Directory.EnumerateFiles(folder, "*.yaml", SearchOption.AllDirectories)
      .Select(path => (Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/'), File.ReadAllText(path)))]);
  }

  /// <summary>An entry made normative, with the normative text the metadata then requires.</summary>
  private static string Normative(string text) => text
    .Replace("status: draft", "status: normative", StringComparison.Ordinal)
    .Replace("normative: \"\"", "normative: \"The Adler-32 checksum of RFC 1950 §8.2.\"", StringComparison.Ordinal)
    .Replace("tests: []", $"tests: [{Feature}]", StringComparison.Ordinal)
    .Replace("reviewedRevision: 0", "reviewedRevision: 1", StringComparison.Ordinal);

  private static string Rule(string message, string rule) => $"error PLY0046: {message} (rule: {rule})";

  [Test]
  public void Family_IsRegistered() {
    var family = SpecFamilies.All.OfType<CatalogSpecFamily>().Single();
    Assert.That((family.Folder, family.SchemaPath), Is.EqualTo(("catalog", "spec/schemas/catalog.schema.json")));
  }

  [Test]
  public void Check_RefusesNullArguments() {
    var family = new CatalogSpecFamily();
    using var repository = Repository();
    Assert.Multiple(() => {
      Assert.That(() => family.Check(null!, repository.Tree()), Throws.ArgumentNullException);
      Assert.That(() => family.Check(SpecDocument.Parse("catalog/checksum/adler32.yaml", Seed), null!), Throws.ArgumentNullException);
    });
  }

  [Test]
  public void TheSchema_IsAValidJsonSchema() {
    using var document = System.Text.Json.JsonDocument.Parse(Real("spec/schemas/catalog.schema.json"));
    Assert.That(Json.Schema.MetaSchemas.Draft202012.Evaluate(document.RootElement).IsValid, Is.True);
  }

  /// <summary>Test design 1: the seed is valid in the repository and in the valid fixture tree.</summary>
  [Test]
  public void TheSeed_IsValid() {
    var validation = new SpecValidator(SpecFamilies.All).Run(SpecTree.Load(Path.Combine(_root, "spec"), _root), "catalog");
    Assert.Multiple(() => {
      Assert.That(validation.Diagnostics.Select(DiagnosticRenderer.ToText), Is.Empty);
      Assert.That(validation.Documents, Is.EqualTo(1));
      Assert.That(Entry(Seed), Is.Empty);
      Assert.That(File.ReadAllText(Path.Combine(_fixtures, "valid", "catalog", "checksum", "adler32.yaml")), Is.EqualTo(Seed));
    });
    var fixture = new SpecValidator(SpecFamilies.All).Run(SpecTree.Load(Path.Combine(_fixtures, "valid"), _root), "catalog");
    Assert.That((fixture.Documents, fixture.Diagnostics.Count), Is.EqualTo((1, 0)));
  }

  /// <summary>The vectors of the seed are Adler-32 of RFC 1950 §8.2, computed here independently of every source.</summary>
  [Test]
  public void TheSeedVectors_AreAdler32() {
    static string Adler32(byte[] bytes) {
      uint a = 1, b = 0;
      foreach (var value in bytes) {
        a = (a + value) % 65521;
        b = (b + a) % 65521;
      }

      return ((b << 16) | a).ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
    }

    var vectors = Regex.Matches(Seed, "input: \"([0-9A-F]*)\", output: \"([0-9A-F]+)\"");
    Assert.That(vectors, Has.Count.EqualTo(3));
    foreach (Match vector in vectors)
      Assert.That(Adler32(Convert.FromHexString(vector.Groups[1].Value)), Is.EqualTo(vector.Groups[2].Value));
  }

  // ---- the scenarios and the rule fixtures ----

  [TestCase("pin-matches-corpus", "commit 0000000000000000000000000000000000000000 is not the pin of Hawkynt/Hawkynt.github.io in tooling/corpus/corpus.yaml", "pin-matches-corpus")]
  [TestCase("notice-listed", "redistribution 'notice-required' needs an artifact of kind 'notice'", "notice-listed")]
  [TestCase("vector-export-known", "vectors[0] names export 'adler', declared exports are adler32", "vector-export-known")]
  [TestCase("blocked-has-no-artifacts", "redistribution is blocked but 1 artifact is listed", "blocked-has-no-artifacts")]
  [TestCase("independent-vector", "all 3 vectors are of origin 'upstream'; a normative entry needs a published or independent one", "independent-vector")]
  [TestCase("gpl-no-obligation", "licence 'GPL-3.0-only' requires the obligation output-licence GPL-3.0-or-later", "copyleft-obligation")]
  [TestCase("agpl-open", "licence 'AGPL-3.0-only' is reference-only and requires redistribution 'blocked'", "copyleft-obligation")]
  [TestCase("unique-algorithm", "alias 'checksum.adler32' is already defined by CATALOG.checksum.adler32", "unique-algorithm")]
  [TestCase("layout", "path spec/catalog/adler32.yaml is not catalog/<segment>/.../<name>.yaml with 2 to 8 lower-case segments", "layout")]
  public void ARuleFixture_IsRefusedWithItsRule(string fixture, string message, string rule) {
    var lines = Fixture(fixture);
    Assert.That(lines, Has.Some.Contains(Rule(message, rule)), string.Join("\n", lines));
    Assert.That(lines, Has.All.Contains("(rule: " + rule + ")"));
  }

  [TestCase("odd-hex", "/spec/vectors/0/output:")]
  [TestCase("short-commit", "/spec/source/commit:")]
  [TestCase("extra-property", "/spec/speed:")]
  public void ASchemaFixture_IsPly0040(string fixture, string pointer) {
    var lines = Fixture(fixture);
    Assert.That(lines, Has.Some.Contains("error PLY0040: " + pointer), string.Join("\n", lines));
  }

  /// <summary>Test design 22: one fixture per required property, each refused with a pointer.</summary>
  [Test]
  public void EveryRequiredProperty_HasAFixtureThatIsRefused() {
    var schema = (JsonObject)JsonNode.Parse(Real("spec/schemas/catalog.schema.json"))!;
    var required = ((JsonArray)schema["required"]!).Select(node => (string)node!)
      .Concat(((JsonArray)schema["properties"]!["source"]!["required"]!).Select(node => "source-" + (string)node!)).ToList();
    var fixtures = Directory.GetFiles(Path.Combine(_fixtures, "invalid"), "missing-*.yaml").Select(path => Path.GetFileNameWithoutExtension(path)["missing-".Length..]).ToList();
    Assert.That(fixtures, Is.EquivalentTo(required));
    foreach (var property in required)
      Assert.That(Fixture("missing-" + property), Has.Some.Contains("error PLY0040: "), property);
  }

  /// <summary>A GPL entry that carries the obligation is accepted.</summary>
  [Test]
  public void AGplEntryWithItsObligation_IsAccepted()
    => Assert.That(Entry(File.ReadAllText(Path.Combine(_fixtures, "accepted", "gpl-labelled.yaml"))), Is.Empty);

  // ---- equivalence classes and boundaries ----

  /// <summary>Test design 2: every value of every enumeration is accepted; a value outside is PLY0040.</summary>
  [TestCase("origin: upstream, reference: \"adler.js", "origin: published, reference: \"adler.js")]
  [TestCase("origin: upstream, reference: \"adler.js", "origin: independent, reference: \"adler.js")]
  [TestCase("determinism: deterministic", "determinism: seeded")]
  [TestCase("determinism: deterministic", "determinism: nondeterministic")]
  [TestCase("exactness: exact", "exactness: tolerance")]
  [TestCase("redistribution: notice-required", "redistribution: allowed")]
  [TestCase("artifacts: [{kind: notice, path: LICENSE}]", "artifacts: [{kind: notice, path: LICENSE}, {kind: source, path: a.js}, {kind: vectors, path: v.json}, {kind: model, path: m.bin}]")]
  public void AnEnumerationValue_IsAccepted(string old, string replacement) => Assert.That(Entry(Seeded(old, replacement)), Is.Empty);

  [TestCase("origin: upstream, reference: \"adler.js", "origin: guessed, reference: \"adler.js")]
  [TestCase("determinism: deterministic", "determinism: random")]
  [TestCase("exactness: exact", "exactness: close")]
  [TestCase("redistribution: notice-required", "redistribution: maybe")]
  [TestCase("artifacts: [{kind: notice, path: LICENSE}]", "artifacts: [{kind: binary, path: LICENSE}]")]
  public void AnUnknownEnumerationValue_IsPly0040(string old, string replacement)
    => Assert.That(Entry(Seeded(old, replacement)), Has.Some.Contains("error PLY0040: "));

  /// <summary>Test design 3: allowed with and without artefacts, blocked without; blocked with is the fixture above.</summary>
  [TestCase("artifacts: [{kind: notice, path: LICENSE}]")]
  [TestCase("artifacts: []")]
  public void AllowedRedistribution_TakesAnyArtifacts(string artifacts)
    => Assert.That(Entry(Seeded("redistribution: notice-required", "redistribution: allowed").Replace("artifacts: [{kind: notice, path: LICENSE}]", artifacts, StringComparison.Ordinal)), Is.Empty);

  [Test]
  public void BlockedRedistribution_WithoutArtifacts_IsValid()
    => Assert.That(Entry(Seeded("redistribution: notice-required", "redistribution: blocked").Replace("artifacts: [{kind: notice, path: LICENSE}]", "artifacts: []", StringComparison.Ordinal)), Is.Empty);

  [Test]
  public void TwoBlockedArtifacts_AreCountedInThePlural() {
    var text = Seeded("redistribution: notice-required", "redistribution: blocked").Replace("artifacts: [{kind: notice, path: LICENSE}]", "artifacts: [{kind: notice, path: LICENSE}, {kind: source, path: a.js}]", StringComparison.Ordinal);
    Assert.That(Entry(text), Has.Some.Contains(Rule("redistribution is blocked but 2 artifacts are listed", "blocked-has-no-artifacts")));
  }

  /// <summary>Test design 4: a draft may rest on upstream vectors alone; a normative entry with an independent vector is valid.</summary>
  [Test]
  public void OnlyANormativeEntry_NeedsAnIndependentVector() {
    var upstream = Regex.Replace(Seed, "origin: independent", "origin: upstream");
    Assert.Multiple(() => {
      Assert.That(Entry(upstream), Is.Empty);
      Assert.That(Entry(Normative(Seed)), Is.Empty);
    });
  }

  /// <summary>Test design 5 and 14: a repository not in the corpus, and an alternate off its pin.</summary>
  [Test]
  public void ASourceOrAlternateOffThePin_IsRefused() {
    var stranger = Seeded("repository: Hawkynt/Hawkynt.github.io", "repository: someone/else");
    var alternate = Seeded("  determinism: deterministic", "  alternates: [{repository: Hawkynt/PB-Compiler, commit: \"1111111111111111111111111111111111111111\", path: a.cs, language: LANGUAGES.javascript, licence: MIT}]\n  determinism: deterministic");
    var pinned = alternate.Replace("\"1111111111111111111111111111111111111111\"", "0d73acbea185a2597357d53f7ce9acb44758ba76", StringComparison.Ordinal);
    Assert.Multiple(() => {
      Assert.That(Entry(stranger), Has.Some.Contains(Rule("repository someone/else is not listed in tooling/corpus/corpus.yaml", "pin-matches-corpus")));
      Assert.That(Entry(alternate), Has.Some.Contains(Rule("commit 1111111111111111111111111111111111111111 is not the pin of Hawkynt/PB-Compiler in tooling/corpus/corpus.yaml", "pin-matches-corpus")));
      Assert.That(Entry(pinned), Is.Empty);
    });
  }

  /// <summary>Test design 6: commit lengths 39, 40 and 41 and upper-case hex.</summary>
  [TestCase("b3a8a8e92cbca83475986391c3cac56f0b185d2", false)]
  [TestCase("b3a8a8e92cbca83475986391c3cac56f0b185d29", true)]
  [TestCase("b3a8a8e92cbca83475986391c3cac56f0b185d290", false)]
  [TestCase("B3A8A8E92CBCA83475986391C3CAC56F0B185D29", false)]
  public void TheCommit_IsFortyLowerCaseHexDigits(string commit, bool valid) {
    var lines = Entry(Seeded("commit: b3a8a8e92cbca83475986391c3cac56f0b185d29", $"commit: \"{commit}\""));
    Assert.That(lines, valid ? Is.Empty : Has.Some.Contains("error PLY0040: /spec/source/commit:"));
  }

  /// <summary>Test design 7 and 8: inputs may be empty, outputs not; both are whole bytes.</summary>
  [TestCase("input: \"616263\"", "input: \"61\"", true)]
  [TestCase("input: \"616263\"", "input: \"616\"", false)]
  [TestCase("output: \"00000001\"", "output: \"\"", false)]
  public void VectorHex_IsWholeBytes(string old, string replacement, bool valid)
    => Assert.That(Entry(Seeded(old, replacement)), valid ? Is.Empty : Has.Some.Contains("error PLY0040: /spec/vectors/"));

  /// <summary>Test design 9: no vectors and no exports are refused; one of each is enough.</summary>
  [Test]
  public void VectorsAndExports_NeedOneEach() {
    var oneVector = Regex.Replace(Seed, "    - \\{export: adler32, input: \"(616263|57696B697065646961)\".*\\n", "");
    Assert.Multiple(() => {
      Assert.That(Entry(oneVector), Is.Empty);
      Assert.That(Entry(Regex.Replace(Seed, "  vectors:\\n(    - .*\\n)+", "  vectors: []\n")), Has.Some.Contains("error PLY0040: "));
      Assert.That(Entry(Seeded("exports: [{name: adler32, signature: \"(bytes: u8[]) -> u32\"}]", "exports: []")), Has.Some.Contains("error PLY0040: /spec/exports:"));
    });
  }

  /// <summary>Test design 10: the summary holds 1 to 200 characters.</summary>
  [TestCase(0, false)]
  [TestCase(1, true)]
  [TestCase(200, true)]
  [TestCase(201, false)]
  public void TheSummary_HoldsOneToTwoHundredCharacters(int length, bool valid)
    => Assert.That(Entry(Seeded("summary: Adler-32 checksum as used by zlib", $"summary: \"{new string('s', length)}\"")), valid ? Is.Empty : Has.Some.Contains("error PLY0040: /spec/summary:"));

  /// <summary>Test design 11: one segment is too few, two and eight fit, nine are too many - in the path and in the algorithm.</summary>
  [TestCase(1, false)]
  [TestCase(2, true)]
  [TestCase(8, true)]
  [TestCase(9, false)]
  public void TheAlgorithm_HasTwoToEightSegments(int count, bool valid) {
    var segments = Enumerable.Range(0, count).Select(index => count == 2 && index == 1 ? "adler32" : count == 2 ? "checksum" : "s" + index).ToArray();
    var algorithm = string.Join('.', segments);
    var text = Seed.Replace("CATALOG.checksum.adler32", "CATALOG." + algorithm, StringComparison.Ordinal).Replace("algorithm: checksum.adler32", "algorithm: " + algorithm, StringComparison.Ordinal);
    var lines = Lines(("catalog/" + string.Join('/', segments) + ".yaml", text));
    Assert.That(lines, valid ? Is.Empty : Has.Some.Contains("error PLY0040: /spec/algorithm:"), string.Join("\n", lines));
  }

  /// <summary>Test design 12: each optional property, present; a 65-character alias, a duplicate tag and an alternate without its licence are refused.</summary>
  [TestCase("  aliases: [adler, adler-32]\n", true)]
  [TestCase("  tags: [checksum, zlib]\n", true)]
  [TestCase("  vectorSets: [{export: adler32, file: tests/vectors/adler32.json, origin: published, reference: RFC 1950}]\n", true)]
  [TestCase("  alternates: [{repository: Hawkynt/PB-Compiler, commit: 0d73acbea185a2597357d53f7ce9acb44758ba76, path: a.cs, language: LANGUAGES.javascript, licence: MIT}]\n", true)]
  [TestCase("  aliases: [aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa]\n", false)]
  [TestCase("  tags: [zlib, zlib]\n", false)]
  [TestCase("  alternates: [{repository: Hawkynt/PB-Compiler, commit: 0d73acbea185a2597357d53f7ce9acb44758ba76, path: a.cs, language: LANGUAGES.javascript}]\n", false)]
  public void AnOptionalProperty_IsCheckedWhenPresent(string line, bool valid)
    => Assert.That(Entry(Seeded("  determinism: deterministic\n", line + "  determinism: deterministic\n")), valid ? Is.Empty : Has.Some.Contains("error PLY0040: "));

  [Test]
  public void TheSourceProfile_IsOptional() {
    var withProfile = Seeded("    language: LANGUAGES.javascript", "    language: LANGUAGES.javascript\n    profile: es2022");
    var withoutObligations = Seeded("  obligations: [{kind: notice, text: \"keep the LGPL-3.0-or-later notice of the source\", appliesTo: all}]\n", "");
    Assert.That((Entry(withProfile), Entry(withoutObligations)), Is.EqualTo((Array.Empty<string>(), Array.Empty<string>())));
  }

  /// <summary>Test design 13: a vector set alone is a vector source; neither is refused.</summary>
  [Test]
  public void VectorSets_CanStandInForVectors() {
    var empty = Regex.Replace(Seed, "  vectors:\\n(    - .*\\n)+", "  vectors: []\n");
    var sets = empty.Replace("  determinism:", "  vectorSets: [{export: adler32, file: tests/vectors/adler32.json, origin: independent, reference: zlib}]\n  determinism:", StringComparison.Ordinal);
    var unknown = sets.Replace("vectorSets: [{export: adler32", "vectorSets: [{export: crc", StringComparison.Ordinal);
    Assert.Multiple(() => {
      Assert.That(Entry(sets), Is.Empty);
      Assert.That(Entry(Normative(sets)), Is.Empty, "an independent vector set satisfies a normative entry");
      Assert.That(Entry(unknown), Has.Some.Contains(Rule("vectorSets[0] names export 'crc', declared exports are adler32", "vector-export-known")));
    });
  }

  /// <summary>Test design 24 and the other layout rules: the ID and the algorithm follow from the path.</summary>
  [Test]
  public void TheIdAndTheAlgorithm_FollowFromThePath() {
    Assert.Multiple(() => {
      Assert.That(Entry(Seeded("id: CATALOG.checksum.adler32", "id: CATALOG.checksum.adler")), Has.Some.Contains(Rule("id 'CATALOG.checksum.adler' does not match path spec/catalog/checksum/adler32.yaml, expected 'CATALOG.checksum.adler32'", "layout")));
      Assert.That(Entry(Seeded("algorithm: checksum.adler32", "algorithm: hash.adler32")), Has.Some.Contains(Rule("algorithm 'hash.adler32' does not match path spec/catalog/checksum/adler32.yaml", "layout")));
      Assert.That(Lines(("catalog/Checksum/adler32.yaml", Seed)), Has.Some.Contains(Rule("path spec/catalog/Checksum/adler32.yaml is not catalog/<segment>/.../<name>.yaml with 2 to 8 lower-case segments", "layout")));
    });
  }

  /// <summary>A layout problem stops the other rules: a misplaced entry is not checked against its pin.</summary>
  [Test]
  public void ALayoutProblem_IsTheOnlyProblem() {
    var lines = Lines(("catalog/adler32.yaml", Seeded("commit: b3a8a8e92cbca83475986391c3cac56f0b185d29", "commit: \"0000000000000000000000000000000000000000\"").Replace("CATALOG.checksum.adler32", "CATALOG.adler32", StringComparison.Ordinal)));
    Assert.That(lines, Has.All.Contains("(rule: layout)"));
  }

  [Test]
  public void TwoEntriesClaimingOneAlias_AreRefused() {
    var crc = Seed.Replace("CATALOG.checksum.adler32", "CATALOG.checksum.crc32", StringComparison.Ordinal).Replace("algorithm: checksum.adler32", "algorithm: checksum.crc32\n  aliases: [fast]", StringComparison.Ordinal);
    var adler = Seeded("algorithm: checksum.adler32", "algorithm: checksum.adler32\n  aliases: [fast]");
    Assert.That(Lines(("catalog/checksum/adler32.yaml", adler), ("catalog/checksum/crc32.yaml", crc)), Is.EqualTo(new[] {
      "catalog/checksum/crc32.yaml(14,13): " + Rule("alias 'fast' is already defined by CATALOG.checksum.adler32", "unique-algorithm")
    }));
  }

  /// <summary>An earlier entry that fails its schema - an algorithm that is no text, an alias that is a number - claims no name.</summary>
  [Test]
  public void AnInvalidEarlierEntry_ClaimsNoName() {
    var broken = Seed.Replace("CATALOG.checksum.adler32", "CATALOG.checksum.aaa", StringComparison.Ordinal)
      .Replace("algorithm: checksum.adler32", "algorithm: [checksum.adler32]\n  aliases: [7]", StringComparison.Ordinal);
    var lines = Lines(("catalog/checksum/aaa.yaml", broken), ("catalog/checksum/adler32.yaml", Seed));
    Assert.That(lines, Has.All.StartsWith("catalog/checksum/aaa.yaml").And.All.Contains("error PLY0040: "), string.Join("\n", lines));
  }

  [Test]
  public void ReferencesToMissingDocuments_ArePly0043() {
    var lines = Entry(Seeded("requires: [TYPES.u32]", "requires: [TYPES.u33]").Replace("LANGUAGES.javascript", "LANGUAGES.cobol", StringComparison.Ordinal));
    Assert.That(lines.Count(line => line.Contains("error PLY0043: ", StringComparison.Ordinal)), Is.EqualTo(2), string.Join("\n", lines));
  }

  [Test]
  public void ALicenceThatIsNoExpression_IsRefused()
    => Assert.That(Entry(Seeded("licence: LGPL-3.0-or-later", "licence: \"MIT AND\"")), Has.Some.Contains("is not an SPDX expression: ").And.Some.Contains("(rule: copyleft-obligation)"));

  [Test]
  public void AReferenceOnlyLicence_IsFineWhenBlocked() {
    var text = Seeded("licence: LGPL-3.0-or-later", "licence: GPL-2.0-only").Replace("redistribution: notice-required", "redistribution: blocked", StringComparison.Ordinal).Replace("artifacts: [{kind: notice, path: LICENSE}]", "artifacts: []", StringComparison.Ordinal);
    Assert.That(Entry(text), Is.Empty);
  }

  /// <summary>Without a corpus manifest or a licence policy the rules that need them say so rather than pass.</summary>
  [Test]
  public void AMissingManifestOrPolicy_IsReported() {
    var noCorpus = Lines(Repository(corpus: false), ("catalog/checksum/adler32.yaml", Seed));
    var noPolicy = Lines(Repository(policy: false), ("catalog/checksum/adler32.yaml", Seed));
    Assert.Multiple(() => {
      Assert.That(noCorpus, Has.Some.Contains("the pin of Hawkynt/Hawkynt.github.io cannot be checked: tooling/corpus/corpus.yaml is not a valid corpus manifest").And.Some.Contains("(rule: pin-matches-corpus)"));
      Assert.That(noPolicy, Has.Some.Contains("licence 'LGPL-3.0-or-later' cannot be checked: tooling/licensing/policy.yaml is not a valid licence policy").And.Some.Contains("(rule: copyleft-obligation)"));
    });
  }

}
