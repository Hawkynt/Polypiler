using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Catalog.Import;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Catalog.Import;

/// <summary><see cref="CatalogDocument"/> and <see cref="ProtocolRegistry"/> (#600).</summary>
[TestFixture]
public sealed class CatalogDocumentTests {

  private static CatalogDocument Full() => new() {
    Family = "demo",
    Descriptor = "d.yaml",
    Title = "T \"quoted\"",
    Owner = "Hawkynt",
    Issue = "CAT-IMPORT-TOOL",
    Tests = ["t1"],
    Algorithm = "demo.a.b",
    Aliases = ["x"],
    Tags = ["y"],
    Summary = "Ünïcode summary",
    Source = new("o/r", "0123456789abcdef0123456789abcdef01234567", "p.c", "c", "c99", null),
    Alternates = [new("o/s", "0123456789abcdef0123456789abcdef01234567", "q.py", "python", null, "MIT")],
    Exports = [new("f", "(bytes: u8[]) -> u8")],
    Variants = [new("w", ImmutableSortedDictionary.CreateRange<string, string>(StringComparer.Ordinal, [new("k", "v"), new("a", "b")]))],
    Requires = ["TYPES.u8"],
    Vectors = [new("f", "", "00", "upstream", "r")],
    VectorSets = [new("f", "vectors/demo.a.b.vectors.json", "published", "s")],
    Determinism = "seeded",
    Exactness = "tolerance",
    Licence = "MIT",
    Redistribution = "notice-required",
    Obligations = [new("notice", "keep", "all")],
    Artifacts = [new("notice", "LICENSE")]
  };

  [Test]
  public void AWrittenDocument_ReadsBack() {
    var document = Full();
    var text = document.Write();
    Assert.That(text, Does.StartWith("# Imported by polypiler-tooling catalog import from family 'demo' (d.yaml); edit the descriptor, not this file.\nid: \"CATALOG.demo.a.b\"\n"));
    Assert.That(text, Does.Contain("language: \"LANGUAGES.c\", profile: \"c99\"}").And.Contain("parameters: {\"a\": \"b\", \"k\": \"v\"}").And.Contain("Ünïcode").And.Not.Contain("\r"));
    var back = CatalogDocument.Parse(text);
    Assert.That(back.Write(), Is.EqualTo(text));
    Assert.That((back.Family, back.Descriptor, back.Title, back.Alternates.Single().Licence, back.Variants.Single().Parameters["k"]), Is.EqualTo(("demo", "d.yaml", "T \"quoted\"", "MIT", "v")));
  }

  [Test]
  public void AnEmptyDocument_WritesEmptyLists() {
    var text = (Full() with { Family = null, Alternates = [], Vectors = [], Obligations = [] }).Write();
    Assert.That(text, Does.StartWith("id: ").And.Contain("  alternates: []\n").And.Contain("  vectors: []\n").And.Contain("  obligations: []\n"));
    Assert.That(CatalogDocument.Parse(text).Family, Is.Null);
  }

  [Test]
  public void TheHandWrittenAdlerDocument_Reads() {
    var document = CatalogDocument.Parse(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "catalog", "checksum", "adler32.yaml")));
    Assert.That((document.Family, document.Algorithm, document.Source.Language, document.Source.Profile, document.Vectors.Length, document.IntroducedIn), Is.EqualTo(((string?)null, "checksum.adler32", "javascript", (string?)null, 3, "P2")));
    Assert.That((document.Aliases, document.Alternates, document.VectorSets), Is.EqualTo((ImmutableArray<string>.Empty, ImmutableArray<DocumentSource>.Empty, ImmutableArray<DocumentVectorSet>.Empty)));
  }

  [Test]
  public void DefaultsFillWhatADocumentLeavesOut() {
    var document = CatalogDocument.Parse("""
      title: t
      owner: o
      issue: i
      spec:
        algorithm: a.b
        summary: s
        source: {repository: o/r, commit: c, path: p, language: c}
        variants: [{name: v}]
        vectors: [{export: f, origin: upstream, reference: r}]
        licence: MIT
        redistribution: allowed
      """);
    Assert.That((document.Version, document.Status, document.ReviewedRevision, document.Compatibility, document.Normative, document.Determinism, document.Exactness), Is.EqualTo((1, "draft", 0, "none", "", "deterministic", "exact")));
    Assert.That((document.Variants.Single().Parameters.Count, document.Vectors.Single().Input, document.Vectors.Single().Output), Is.EqualTo((0, "", "")));
  }

  [TestCase("a: [", "not YAML")]
  [TestCase("", "expected a spec document with a 'spec' mapping")]
  [TestCase("a: 1", "expected a spec document with a 'spec' mapping")]
  [TestCase("spec: 1", "expected a spec document with a 'spec' mapping")]
  [TestCase("title: t\nowner: o\nissue: i\nspec: {algorithm: a, summary: s, licence: l, redistribution: r}", "'spec.source' is missing")]
  [TestCase("title: t\nowner: o\nissue: i\nversion: x\nspec: {}", "'version' is not a number")]
  [TestCase("title: [t]\nspec: {}", "expected a scalar")]
  [TestCase("owner: o\nspec: {}", "'title' is missing")]
  [TestCase("title: t\nowner: o\nissue: i\ntests: x\nspec: {}", "'tests' is not a list")]
  [TestCase("title: t\nowner: o\nissue: i\nspec: {algorithm: a, summary: s, source: {repository: o, commit: c, path: p, language: c}, exports: x}", "'exports' is not a list")]
  [TestCase("title: t\nowner: o\nissue: i\nspec: {algorithm: a, summary: s, source: {repository: o, commit: c, path: p, language: c}, exports: [x]}", "'exports' holds an item that is not a mapping")]
  public void AMalformedDocument_IsRefused(string text, string reason)
    => Assert.That(Assert.Throws<FormatException>(() => CatalogDocument.Parse(text))!.Message, Does.StartWith(reason));

  [Test]
  public void AnAlternateWithoutLicence_IsWrittenWithAnEmptyOne()
    => Assert.That((Full() with { Alternates = [new("o/s", "c", "q.py", "python", null, null)] }).Write(), Does.Contain("language: \"LANGUAGES.python\", licence: \"\"}"));

  [Test]
  public void Parse_RefusesNull()
    => Assert.Throws<ArgumentNullException>(() => CatalogDocument.Parse(null!));

  [Test]
  public void ThePath_FollowsTheId()
    => Assert.That(CatalogDocument.PathOf(AlgorithmId.Parse("demo.checksum.fletcher16")), Is.EqualTo("catalog/demo/checksum/fletcher16.yaml"));

  [Test]
  public void TheRegistry_KnowsDirectAndWhatItLists() {
    Assert.That((ProtocolRegistry.DirectOnly.IsRegistered("direct"), ProtocolRegistry.DirectOnly.IsRegistered("round-trip")), Is.EqualTo((true, false)));
    var registry = ProtocolRegistry.Parse("schema: 1\nprotocols: [{name: round-trip, description: d}]\nbindings: []\n");
    Assert.That((registry.IsRegistered("direct"), registry.IsRegistered("round-trip")), Is.EqualTo((true, true)));
  }

  [Test]
  public void TheCommittedRegistry_Loads()
    => Assert.That(ProtocolRegistry.Load(PrototypeFixture.RepositoryRoot).IsRegistered("direct"), Is.True);

  [Test]
  public void ATreeWithoutRegistry_HasDirectOnly() {
    using var tree = new TempTree();
    Assert.That(ProtocolRegistry.Load(tree.Root), Is.SameAs(ProtocolRegistry.DirectOnly));
  }

  [TestCase("a: [", "tooling/catalog/protocols.yaml: not YAML")]
  [TestCase("", "tooling/catalog/protocols.yaml: expected 'protocols'")]
  [TestCase("[1]", "tooling/catalog/protocols.yaml: expected 'protocols'")]
  [TestCase("schema: 1", "tooling/catalog/protocols.yaml: expected 'protocols'")]
  [TestCase("protocols: x", "tooling/catalog/protocols.yaml: expected 'protocols'")]
  [TestCase("protocols: [x]", "tooling/catalog/protocols.yaml: expected 'protocols'")]
  [TestCase("protocols: [{description: d}]", "tooling/catalog/protocols.yaml: expected 'protocols'")]
  [TestCase("protocols: [{name: ''}]", "tooling/catalog/protocols.yaml: expected 'protocols'")]
  [TestCase("protocols: [{name: [x]}]", "tooling/catalog/protocols.yaml: expected 'protocols'")]
  public void AMalformedRegistry_IsRefused(string text, string reason)
    => Assert.That(Assert.Throws<FormatException>(() => ProtocolRegistry.Parse(text))!.Message, Does.StartWith(reason));

}
