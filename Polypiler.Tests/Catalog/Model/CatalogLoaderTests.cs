using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Core.Verification.Gates;

namespace Polypiler.Tests.Catalog.Model;

/// <summary><see cref="CatalogLoader"/> (#291), one test per row of the issue's test design and per model rule.</summary>
[TestFixture]
public sealed class CatalogLoaderTests {

  private static string[] Rules(CatalogLoadResult result) => [.. result.Problems.Select(problem => problem.Rule)];

  private static CatalogProblem Single(CatalogLoadResult result) {
    Assert.That(result.Catalog, Is.Null);
    Assert.That(result.Problems, Has.Length.EqualTo(1), string.Join("\n", result.Problems));
    return result.Problems[0];
  }

  /// <summary>Test design 1.</summary>
  [Test]
  public void TheGoodCatalogue_LoadsInOrdinalOrder() {
    var result = CatalogTesting.Load(CatalogTesting.Fixture("good"));
    Assert.That(result.Problems, Is.Empty);
    var catalog = result.Catalog!;
    Assert.That(catalog.Entries.Select(entry => entry.Id.Value), Is.EqualTo(new[] { "checksum.adler32", "demo.arithmetic.restricted", "demo.arithmetic.sum32" }));
    Assert.That(catalog.Root, Is.EqualTo(CatalogTesting.Fixture("good")));

    var adler = catalog.Find(AlgorithmId.Parse("checksum.adler32"))!;
    Assert.That(adler.Source, Is.EqualTo(new SourceArtifact("Hawkynt/Hawkynt.github.io", "b3a8a8e92cbca83475986391c3cac56f0b185d29", "Cipher/algorithms/checksum/adler.js", "LANGUAGES.javascript", null)));
    Assert.That(adler.Vectors.Select(vector => (Convert.ToHexString(vector.Input.Span), Convert.ToHexString(vector.Output.Span), vector.Origin)), Is.EqualTo(new[] {
      ("", "00000001", VectorOrigin.Upstream), ("616263", "024D0127", VectorOrigin.Independent), ("57696B697065646961", "11E60398", VectorOrigin.Independent)
    }));
    Assert.That((adler.Title, adler.Summary, adler.Determinism, adler.Exactness, adler.Licence, adler.Redistribution, adler.SourceUse, adler.OutputLicence, adler.Redistributable),
      Is.EqualTo(("Adler-32 checksum", "Adler-32 checksum as used by zlib", Determinism.Deterministic, Exactness.Exact, "LGPL-3.0-or-later", Redistribution.NoticeRequired, SourceUse.Translate, "LGPL-3.0-or-later", true)));
    Assert.That(adler.Obligations.Single(), Is.EqualTo(new LicenceObligation(ObligationKind.Notice, "keep the LGPL-3.0-or-later notice of the source", "all")));
    Assert.That(adler.Exports.Single(), Is.EqualTo(new Export("adler32", "(bytes: u8[]) -> u32")));

    var sum = catalog.Find(AlgorithmId.Parse("demo.arithmetic.sum32"))!;
    Assert.That((sum.Aliases.Single(), string.Join(",", sum.Tags), sum.Variants.Single().Name, sum.Variants.Single().Parameters["width"], sum.Targets.Single()),
      Is.EqualTo(("byte-sum", "demo,arithmetic", "wrapping", "32", new TargetState("LANGUAGES.csharp", "net10", GateState.Planned))));

    var restricted = catalog.Find(AlgorithmId.Parse("demo.arithmetic.restricted"))!;
    Assert.That((restricted.SourceUse, restricted.OutputLicence, restricted.Redistributable, restricted.Obligations.Single().Kind), Is.EqualTo((SourceUse.None, "LicenseRef-NoRedistribution", false, ObligationKind.NoRedistribution)));
    Assert.That(catalog.Find(AlgorithmId.Parse("demo.arithmetic.missing")), Is.Null);
  }

  /// <summary>Test design 2: the directory and its index give the same catalogue.</summary>
  [Test]
  public void DirectoryAndIndex_GiveTheSameCatalogue() {
    var byDirectory = CatalogTesting.Load(CatalogTesting.Fixture("good")).Catalog!;
    var byIndex = CatalogTesting.Load(Path.Combine(CatalogTesting.Fixture("good"), "index.json")).Catalog!;
    Assert.That(byIndex.Root, Is.EqualTo(byDirectory.Root));
    Assert.That(byIndex.Entries.Select(Describe), Is.EqualTo(byDirectory.Entries.Select(Describe)));
  }

  private static string Describe(CatalogEntry entry)
    => $"{entry} {string.Join(";", entry.Vectors.Select(vector => Convert.ToHexString(vector.Input.Span) + ">" + Convert.ToHexString(vector.Output.Span)))} {string.Join(";", entry.VectorSets)} {string.Join(";", entry.Aliases)}";

  /// <summary>Test design 3 and 4: the licence decides the source use and the output licence.</summary>
  [TestCase("MIT", "allowed", SourceUse.Translate, "MIT")]
  [TestCase("LGPL-3.0-or-later", "notice-required", SourceUse.Translate, "LGPL-3.0-or-later")]
  [TestCase("GPL-3.0-only", "notice-required", SourceUse.Translate, "GPL-3.0-or-later")]
  [TestCase("MIT AND GPL-3.0-only", "notice-required", SourceUse.Translate, "GPL-3.0-or-later")]
  [TestCase("MIT OR GPL-3.0-only", "allowed", SourceUse.Translate, "MIT OR GPL-3.0-only")]
  [TestCase("MIT OR GPL-2.0-only", "allowed", SourceUse.Translate, "MIT OR GPL-2.0-only")]
  [TestCase("MIT AND GPL-2.0-only", "blocked", SourceUse.ReferenceOnly, "MIT AND GPL-2.0-only")]
  [TestCase("GPL-2.0-only", "blocked", SourceUse.ReferenceOnly, "GPL-2.0-only")]
  [TestCase("LicenseRef-NoRedistribution", "blocked", SourceUse.None, "LicenseRef-NoRedistribution")]
  [TestCase("MIT AND", "blocked", SourceUse.None, "MIT AND")]
  public void TheLicence_DecidesUseAndOutput(string licence, string redistribution, SourceUse use, string output) {
    using var catalog = new TempCatalog().Entry("checksum.adler32", entry => {
      entry["licence"] = licence;
      entry["redistribution"] = redistribution;
    });
    var result = catalog.Load();
    Assert.That(result.Problems, Is.Empty, string.Join("\n", result.Problems));
    var entry = result.Catalog!.Find(AlgorithmId.Parse("checksum.adler32"))!;
    Assert.That((entry.SourceUse, entry.OutputLicence, entry.Redistributable), Is.EqualTo((use, output, redistribution != "blocked")));
  }

  /// <summary>Test design 5: inline vectors, a vector set, and both, all reachable through the catalogue.</summary>
  [Test]
  public void Vectors_InlineInASetAndBoth() {
    using var copy = new TempCatalog().Entry("demo.arithmetic.restricted", entry => entry["vectors"] = new JsonArray(
      new JsonObject { ["export"] = "sum32", ["input"] = "FF", ["output"] = "000000FF", ["origin"] = "published", ["reference"] = "by definition" }));
    var catalog = copy.Load().Catalog!;
    string[] Of(string id) => [.. catalog.Vectors(catalog.Find(AlgorithmId.Parse(id))!).Select(vector => $"{vector.Export}:{Convert.ToHexString(vector.Input.Span)}>{Convert.ToHexString(vector.Output.Span)}:{vector.Origin}")];
    Assert.That(Of("checksum.adler32"), Has.Length.EqualTo(3));
    Assert.That(Of("demo.arithmetic.restricted"), Is.EqualTo(new[] { "sum32:FF>000000FF:Published", "sum32:010203>00000006:Independent" }));

    var good = CatalogTesting.Good();
    var vector = good.Vectors(good.Find(AlgorithmId.Parse("demo.arithmetic.restricted"))!).Single();
    Assert.That((vector.Reference, vector.Origin), Is.EqualTo(("python3: sum(b) % 2**32", VectorOrigin.Independent)));
  }

  [Test]
  public void AVectorThatExpectsATrap_HasAnEmptyOutput() {
    using var copy = new TempCatalog();
    File.WriteAllText(Path.Combine(copy.Directory, "vectors", "restricted.vectors.json"), """
      {
        "schema": 1,
        "fixture": "catalog.demo.arithmetic.restricted",
        "provenance": { "kind": "published", "source": "tests/fixtures/catalog/model", "detail": "a trap in place of an expected value", "generatedBy": "hand" },
        "export": "sum32",
        "signature": { "parameters": [ { "name": "x", "type": "u32", "mode": "in" } ], "result": "u32" },
        "vectors": [ { "name": "trap", "input": { "hex": "ffffffff" }, "expectedTrap": "result-type" } ]
      }
      """);
    var result = copy.Load();
    Assert.That(result.Problems, Is.Empty, string.Join("\n", result.Problems));
    var catalog = result.Catalog!;
    Assert.That(catalog.Vectors(catalog.Find(AlgorithmId.Parse("demo.arithmetic.restricted"))!).Single().Output.Length, Is.Zero);
  }

  /// <summary>Test design 8.</summary>
  [Test]
  public void AnEmptyCatalogue_LoadsWithoutProblems() {
    using var copy = new TempCatalog().Edit(root => root["entries"] = new JsonArray());
    var result = copy.Load();
    Assert.That((result.Problems.Length, result.Catalog!.Entries.Length), Is.EqualTo((0, 0)));
  }

  /// <summary>Test design 9.</summary>
  [Test]
  public void AnEmptyInput_IsAnEmptyByteString() {
    var adler = CatalogTesting.Good().Find(AlgorithmId.Parse("checksum.adler32"))!;
    Assert.That(adler.Vectors[0].Input.Length, Is.Zero);
  }

  /// <summary>Test design 10: the fixtures of index-format.</summary>
  [TestCase("broken-json", "not JSON:")]
  [TestCase("schema-2", "$.schemaVersion: 2 is not the supported schema version 1")]
  public void ABrokenIndex_IsIndexFormat(string fixture, string message) {
    var problem = Single(CatalogTesting.Load(CatalogTesting.Fixture(fixture)));
    Assert.That((problem.Rule, problem.EntryId), Is.EqualTo(("index-format", (string?)null)));
    Assert.That(problem.Message, Does.StartWith(message));
  }

  /// <summary>Test design 10 and 16: every shape the index can break in.</summary>
  [TestCase("$", "root", "[]", "$: expected an object, found array")]
  [TestCase("$", "extra", "1", "$: unknown property 'extra'")]
  [TestCase("$", "-entries", null, "$: missing property 'entries'")]
  [TestCase("$", "schemaVersion", "\"1\"", "$.schemaVersion: \"1\" is not the supported schema version 1")]
  [TestCase("$", "schemaVersion", "1.5", "$.schemaVersion: 1.5 is not the supported schema version 1")]
  [TestCase("$", "entries", "{}", "$.entries: expected an array, found object")]
  [TestCase("checksum.adler32", "extra", "1", "$.entries[1]: unknown property 'extra'")]
  [TestCase("checksum.adler32", "-tags", null, "$.entries[1]: missing property 'tags'")]
  [TestCase("checksum.adler32", "title", "7", "$.entries[1].title: expected a string, found number")]
  [TestCase("checksum.adler32", "aliases", "[1]", "$.entries[1].aliases[0]: expected a string, found number")]
  [TestCase("checksum.adler32", "source", "\"x\"", "$.entries[1].source: expected an object, found string")]
  [TestCase("checksum.adler32", "determinism", "\"random\"", "$.entries[1].determinism: 'random' is not one of deterministic, seeded, nondeterministic")]
  [TestCase("checksum.adler32", "vectors", "[{\"export\":\"adler32\",\"input\":\"0\",\"output\":\"00\",\"origin\":\"upstream\",\"reference\":\"r\"}]", "$.entries[1].vectors[0].input: '0' is not hex bytes")]
  [TestCase("checksum.adler32", "vectors", "[{\"export\":\"adler32\",\"input\":\"GG\",\"output\":\"00\",\"origin\":\"upstream\",\"reference\":\"r\"}]", "$.entries[1].vectors[0].input: 'GG' is not hex bytes")]
  [TestCase("checksum.adler32", "targets", "[{\"language\":\"l\",\"profile\":\"p\",\"state\":\"done\"}]", "$.entries[1].targets[0].state: 'done' is no gate state")]
  [TestCase("checksum.adler32", "variants", "[{\"name\":\"v\",\"parameters\":[]}]", "$.entries[1].variants[0].parameters: expected an object, found array")]
  [TestCase("checksum.adler32", "obligations", "[{\"kind\":\"pay\",\"text\":\"t\",\"appliesTo\":\"all\"}]", "$.entries[1].obligations[0].kind: 'pay' is not one of notice, attribution, source-offer, no-redistribution, research-only")]
  public void AnIndexOfTheWrongShape_IsIndexFormat(string where, string property, string? value, string message) {
    using var copy = new TempCatalog();
    if (where == "$" && property == "root")
      File.WriteAllText(copy.Index, value);
    else if (where == "$")
      copy.Edit(root => Set(root, property, value));
    else
      copy.Entry(where, entry => Set(entry, property, value));
    var problem = Single(copy.Load());
    Assert.That((problem.Rule, problem.Message), Is.EqualTo(("index-format", message)));
    Assert.That(problem.EntryId, Is.EqualTo(where is "$" ? null : where));
  }

  private static void Set(JsonObject target, string property, string? value) {
    if (property.StartsWith('-'))
      target.Remove(property[1..]);
    else
      target[property] = JsonNode.Parse(value!);
  }

  [Test]
  public void AnEntryThatIsNoObject_IsIndexFormatWithoutAnId() {
    using var copy = new TempCatalog().Edit(root => root["entries"]!.AsArray().Add(5));
    var problem = Single(copy.Load());
    Assert.That((problem.Rule, problem.Message, problem.EntryId), Is.EqualTo(("index-format", "$.entries[3]: expected an object, found number", (string?)null)));
  }

  [Test]
  public void EveryOptionalShape_IsRead() {
    using var copy = new TempCatalog().Entry("checksum.adler32", entry => {
      entry["source"]!["profile"] = "es2020";
      entry["alternates"] = new JsonArray(new JsonObject { ["repository"] = "zlib/zlib", ["commit"] = new string('a', 40), ["path"] = "adler32.c", ["language"] = "LANGUAGES.c", ["profile"] = null });
      entry["determinism"] = "seeded";
      entry["exactness"] = "tolerance";
      entry["obligations"] = new JsonArray(
        new JsonObject { ["kind"] = "attribution", ["text"] = "a", ["appliesTo"] = "all" },
        new JsonObject { ["kind"] = "source-offer", ["text"] = "s", ["appliesTo"] = "source" },
        new JsonObject { ["kind"] = "research-only", ["text"] = "r", ["appliesTo"] = "all" });
      entry["vectors"]![0]!["origin"] = "published";
    });
    var result = copy.Load();
    Assert.That(result.Problems, Is.Empty, string.Join("\n", result.Problems));
    var adler = result.Catalog!.Find(AlgorithmId.Parse("checksum.adler32"))!;
    Assert.That((adler.Source.Profile, adler.Alternates.Single().Path, adler.Determinism, adler.Exactness, adler.Vectors[0].Origin),
      Is.EqualTo(("es2020", "adler32.c", Determinism.Seeded, Exactness.Tolerance, VectorOrigin.Published)));
    Assert.That(adler.Obligations.Select(obligation => obligation.Kind), Is.EqualTo(new[] { ObligationKind.Attribution, ObligationKind.SourceOffer, ObligationKind.ResearchOnly }));
  }

  [Test]
  public void NondeterministicAndEveryGateState_AreRead() {
    using var copy = new TempCatalog().Entry("demo.arithmetic.sum32", entry => {
      entry["determinism"] = "nondeterministic";
      entry["targets"] = new JsonArray(new JsonObject { ["language"] = "LANGUAGES.javascript", ["profile"] = "es2022", ["state"] = "performance-validated" });
    });
    var sum = copy.Load().Catalog!.Find(AlgorithmId.Parse("demo.arithmetic.sum32"))!;
    Assert.That((sum.Determinism, sum.Targets.Single().State), Is.EqualTo((Determinism.Nondeterministic, GateState.PerformanceValidated)));
  }

  /// <summary>Test design 16.</summary>
  [Test]
  public void AMissingIndex_IsIndexFormatNotFound() {
    var nowhere = Path.Combine(CatalogTesting.Fixtures, "nowhere");
    var problem = Single(CatalogTesting.Load(nowhere));
    Assert.That((problem.Rule, problem.Message), Is.EqualTo(("index-format", $"catalogue index '{nowhere}' not found")));
    var empty = Directory.CreateTempSubdirectory("polypiler-catalog-").FullName;
    try {
      Assert.That(Single(CatalogTesting.Load(empty)).Message, Is.EqualTo($"catalogue index '{Path.Combine(empty, "index.json")}' not found"));
    } finally {
      Directory.Delete(empty);
    }
  }

  [Test]
  public void AnIndexThatCannotBeRead_IsIndexFormat() {
    var directory = Directory.CreateTempSubdirectory("polypiler-catalog-").FullName;
    try {
      Directory.CreateDirectory(Path.Combine(directory, "index.json"));
      var problem = Single(CatalogTesting.Load(directory));
      Assert.That((problem.Rule, problem.Message), Is.EqualTo(("index-format", problem.Message)));
      Assert.That(problem.Message, Does.StartWith($"catalogue index '{Path.Combine(directory, "index.json")}' cannot be read:"));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  [Test]
  public void AnIdOutsideTheGrammar_IsIdGrammar() {
    using var copy = new TempCatalog().Entry("checksum.adler32", entry => entry["id"] = "Checksum.Adler32");
    var problem = Single(copy.Load());
    Assert.That((problem.Rule, problem.EntryId), Is.EqualTo(("id-grammar", "Checksum.Adler32")));
  }

  [Test]
  public void AnIdTwice_IsUniqueId() {
    using var copy = new TempCatalog().Edit(root => root["entries"]!.AsArray().Add(root["entries"]![1]!.DeepClone()));
    var problem = Single(copy.Load());
    Assert.That((problem.Rule, problem.Message, problem.EntryId), Is.EqualTo(("unique-id", "the ID 'checksum.adler32' is defined more than once", "checksum.adler32")));
  }

  /// <summary>Test design 11.</summary>
  [Test]
  public void AnAliasCollidingAfterNormalization_IsAliasCollision() {
    var problem = Single(CatalogTesting.Load(CatalogTesting.Fixture("duplicate-alias")));
    Assert.That((problem.Rule, problem.Message, problem.EntryId), Is.EqualTo(("alias-collision", "alias 'Adler 32' collides with entry 'checksum.adler32' as 'adler32'", "demo.arithmetic.sum32")));
  }

  [Test]
  public void AnAliasEqualToAnotherEntrysAlias_IsAliasCollision() {
    using var copy = new TempCatalog().Entry("checksum.adler32", entry => entry["aliases"] = new JsonArray("BYTE_SUM"));
    var problems = copy.Load().Problems;
    Assert.That(problems.Select(problem => (problem.Rule, problem.EntryId)), Is.EquivalentTo(new[] { ("alias-collision", "checksum.adler32"), ("alias-collision", "demo.arithmetic.sum32") }));
  }

  [Test]
  public void AnAliasOfTheEntrysOwnName_IsNoCollision() {
    using var copy = new TempCatalog().Entry("checksum.adler32", entry => entry["aliases"] = new JsonArray("Adler-32"));
    Assert.That(copy.Load().Problems, Is.Empty);
  }

  /// <summary>
  /// Test design 19: the file order changes nothing, and aliases compare with the invariant culture. The test host
  /// runs in globalization-invariant mode, where no other culture can be set, so the culture-free comparison is
  /// shown by an upper-case alias with a dotted I, which a Turkish lower-casing would turn into another letter.
  /// </summary>
  [Test]
  public void TheFileOrderAndTheCulture_ChangeNothing() {
    var good = CatalogTesting.Good();
    using var reversed = new TempCatalog().Edit(root => root["entries"] = new JsonArray([.. root["entries"]!.AsArray().Reverse().Select(entry => entry!.DeepClone())]));
    Assert.That(reversed.Load().Catalog!.Entries.Select(entry => entry.Id.Value), Is.EqualTo(good.Entries.Select(entry => entry.Id.Value)));
    using var copy = new TempCatalog()
      .Entry("checksum.adler32", entry => entry["aliases"] = new JsonArray("checksum-i"))
      .Entry("demo.arithmetic.sum32", entry => entry["aliases"] = new JsonArray("CHECKSUM-I"));
    Assert.That(Rules(copy.Load()), Is.EqualTo(new[] { "alias-collision", "alias-collision" }));
  }

  /// <summary>Test design 12.</summary>
  [Test]
  public void AReferenceOnlySourceThatIsNotBlocked_IsUseRequiresBlocked() {
    var problem = Single(CatalogTesting.Load(CatalogTesting.Fixture("reference-not-blocked")));
    Assert.That((problem.Rule, problem.EntryId, problem.Message), Is.EqualTo(("use-requires-blocked", "checksum.adler32",
      "licence 'GPL-2.0-only' permits source use 'reference-only' only, so redistribution must be 'blocked', not 'notice-required'")));
  }

  [TestCase("LicenseRef-NoRedistribution", "allowed", "licence 'LicenseRef-NoRedistribution' permits source use 'none' only, so redistribution must be 'blocked', not 'allowed'")]
  public void ADeniedSourceThatIsNotBlocked_IsUseRequiresBlocked(string licence, string redistribution, string message) {
    using var copy = new TempCatalog().Entry("checksum.adler32", entry => {
      entry["licence"] = licence;
      entry["redistribution"] = redistribution;
    });
    Assert.That(Single(copy.Load()).Message, Is.EqualTo(message));
  }

  [Test]
  public void AGplOutputThatIsAllowed_IsGplNeedsNotice() {
    using var copy = new TempCatalog().Entry("checksum.adler32", entry => {
      entry["licence"] = "GPL-3.0-only";
      entry["redistribution"] = "allowed";
    });
    var problem = Single(copy.Load());
    Assert.That((problem.Rule, problem.Message), Is.EqualTo(("gpl-needs-notice", "everything derived from licence 'GPL-3.0-only' carries GPL-3.0-or-later, so redistribution must be 'notice-required', not 'allowed'")));
  }

  /// <summary>Test design 13.</summary>
  [Test]
  public void NoticeRequiredWithoutANotice_IsObligationMissing() {
    using var copy = new TempCatalog().Entry("checksum.adler32", entry => entry["obligations"] = new JsonArray(new JsonObject { ["kind"] = "source-offer", ["text"] = "t", ["appliesTo"] = "all" }));
    var problem = Single(copy.Load());
    Assert.That((problem.Rule, problem.Message), Is.EqualTo(("obligation-missing", "redistribution 'notice-required' needs an obligation of kind 'notice' or 'attribution'")));
  }

  /// <summary>Test design 14: a vector set of the wrong fixture, an absent one and an unreadable one.</summary>
  [Test]
  public void AVectorSetOfAnotherFixture_IsVectorSetMissing() {
    var problem = Single(CatalogTesting.Load(CatalogTesting.Fixture("bad-vector-set")));
    Assert.That((problem.Rule, problem.EntryId, problem.Message), Is.EqualTo(("vector-set-missing", "demo.arithmetic.restricted",
      "vector set 'vectors/restricted.vectors.json' is fixture 'catalog.demo.arithmetic.sum32', expected 'catalog.demo.arithmetic.restricted'")));
  }

  [Test]
  public void AnAbsentOrUnreadableVectorSet_IsVectorSetMissing() {
    using var absent = new TempCatalog();
    File.Delete(Path.Combine(absent.Directory, "vectors", "restricted.vectors.json"));
    Assert.That(Single(absent.Load()).Message, Is.EqualTo("vector set 'vectors/restricted.vectors.json' not found"));

    using var broken = new TempCatalog();
    File.WriteAllText(Path.Combine(broken.Directory, "vectors", "restricted.vectors.json"), "{");
    var problem = Single(broken.Load());
    Assert.That((problem.Rule, problem.Message), Is.EqualTo(("vector-set-missing", problem.Message)));
    Assert.That(problem.Message, Does.StartWith("vector set 'vectors/restricted.vectors.json' cannot be read:"));
  }

  /// <summary>Test design 15.</summary>
  [Test]
  public void AVectorOfAnUndeclaredExport_IsExportUnknown() {
    using var copy = new TempCatalog().Entry("checksum.adler32", entry => entry["vectors"]![1]!["export"] = "adler");
    var problem = Single(copy.Load());
    Assert.That((problem.Rule, problem.Message), Is.EqualTo(("export-unknown", "a vector names export 'adler', declared exports are adler32")));

    using var none = new TempCatalog().Entry("demo.arithmetic.restricted", entry => entry["exports"] = new JsonArray());
    Assert.That(Single(none.Load()).Message, Is.EqualTo("a vector names export 'sum32', declared exports are none"));
  }

  [Test]
  public void AnAlternateThatIsTheSource_IsAlternateIsSource() {
    using var copy = new TempCatalog().Entry("checksum.adler32", entry => entry["alternates"] = new JsonArray(entry["source"]!.DeepClone()));
    var problem = Single(copy.Load());
    Assert.That((problem.Rule, problem.Message), Is.EqualTo(("alternate-is-source", "alternate Hawkynt/Hawkynt.github.io@b3a8a8e92cbca83475986391c3cac56f0b185d29:Cipher/algorithms/checksum/adler.js is the source itself")));
  }

  [Test]
  public void Problems_BecomePLY0900() {
    var withEntry = new CatalogProblem("unique-id", "twice", "a.b").ToDiagnostic("cat");
    var withoutEntry = new CatalogProblem("index-format", "not JSON", null).ToDiagnostic("cat");
    Assert.That((withEntry.Code, withEntry.Message), Is.EqualTo(("PLY0900", "catalogue entry 'a.b' violates rule 'unique-id': twice")));
    Assert.That(withoutEntry.Message, Is.EqualTo("catalogue 'cat' violates rule 'index-format': not JSON"));
    Assert.That(withEntry.ExitCode, Is.EqualTo(Polypiler.Core.ExitCode.EnvironmentError));
  }

  [Test]
  public void NullArguments_AreRefused() {
    Assert.That(() => CatalogLoader.Load(null!, CatalogTesting.Rules), Throws.ArgumentNullException);
    Assert.That(() => CatalogLoader.Load("x", null!), Throws.ArgumentNullException);
    var good = CatalogTesting.Good();
    Assert.That(() => good.Vectors(null!), Throws.ArgumentNullException);
    Assert.That(() => good.ResolveSource(null!), Throws.ArgumentNullException);
  }

}
