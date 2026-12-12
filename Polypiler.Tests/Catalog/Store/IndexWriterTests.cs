using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Tests.Catalog.Model;

namespace Polypiler.Tests.Catalog.Store;

/// <summary><see cref="IndexWriter"/> (#602): the canonical form of <c>index.json</c>.</summary>
[TestFixture]
public sealed class IndexWriterTests {

  [Test]
  public void TheHandWrittenIndex_IsInCanonicalForm() {
    var file = Path.Combine(StoreTree.Fixtures, "tree-a", "catalog", "index.json");
    var loaded = CatalogLoader.Load(file, CatalogTesting.Rules);
    Assert.That(loaded.Problems, Is.Empty, string.Join("\n", loaded.Problems));
    Assert.That(IndexWriter.Serialize(loaded.Catalog!.Entries), Is.EqualTo(File.ReadAllText(file)));
  }

  [Test]
  public void Entries_AreSortedByIdWhateverTheirOrder() {
    var entries = CatalogTesting.Good().Entries;
    Assert.That(IndexWriter.Serialize(entries.Reverse()), Is.EqualTo(IndexWriter.Serialize(entries)));
  }

  [Test]
  public void NoEntries_IsAnEmptyList() => Assert.That(IndexWriter.Serialize([]), Is.EqualTo("{\n  \"schemaVersion\": 1,\n  \"entries\": []\n}\n"));

  [Test]
  public void TheText_HasLfOnlyOneTrailingNewlineAndNoByteOrderMark() {
    var text = IndexWriter.Serialize(CatalogTesting.Good().Entries);
    Assert.That((text.Contains('\r'), text.EndsWith("}\n", StringComparison.Ordinal), text.EndsWith("\n\n", StringComparison.Ordinal), text[0]), Is.EqualTo((false, true, false, '{')));
  }

  [Test]
  public void EveryEnumValue_IsWrittenAsTheLoaderReadsIt() {
    using var copy = new TempCatalog().Entry("demo.arithmetic.sum32", entry => {
      entry["determinism"] = "seeded";
      entry["redistribution"] = "allowed";
      entry["alternates"] = System.Text.Json.Nodes.JsonNode.Parse("""
        [{"repository":"Hawkynt/Polypiler","commit":"0000000000000000000000000000000000000001","path":"a.cs","language":"LANGUAGES.csharp","profile":"net10"}]
        """);
      entry["exactness"] = "tolerance";
      entry["vectors"]![0]!["origin"] = "published";
      entry["vectors"]![1]!["origin"] = "upstream";
      entry["obligations"] = System.Text.Json.Nodes.JsonNode.Parse("""
        [{"kind":"notice","text":"n","appliesTo":"all"},{"kind":"attribution","text":"a","appliesTo":"all"},{"kind":"source-offer","text":"s","appliesTo":"all"},
         {"kind":"no-redistribution","text":"x","appliesTo":"all"},{"kind":"research-only","text":"r","appliesTo":"all"}]
        """);
      entry["targets"]![0]!["state"] = "performance-validated";
    });
    var entries = CatalogTesting.Load(copy.Directory).Catalog!.Entries;
    var text = IndexWriter.Serialize(entries);
    var again = CatalogLoader.Parse(text, copy.Directory, CatalogTesting.Rules);
    Assert.That(again.Problems, Is.Empty, string.Join("\n", again.Problems));
    Assert.That(IndexWriter.Serialize(again.Catalog!.Entries), Is.EqualTo(text));
    Assert.That(text, Does.Contain("\"seeded\"").And.Contain("\"tolerance\"").And.Contain("\"published\"").And.Contain("\"source-offer\"")
      .And.Contain("\"no-redistribution\"").And.Contain("\"research-only\"").And.Contain("\"performance-validated\"").And.Contain("\"allowed\"").And.Contain("\"profile\": \"net10\""));
  }

  [Test]
  public void Null_IsRefused() => Assert.That(() => IndexWriter.Serialize(null!), Throws.ArgumentNullException);

}
