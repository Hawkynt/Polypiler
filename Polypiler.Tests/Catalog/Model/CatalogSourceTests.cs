using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Catalog;

namespace Polypiler.Tests.Catalog.Model;

/// <summary>
/// <see cref="Polypiler.Catalog.Catalog.ResolveSource"/> (test design 18), <see cref="CatalogLocator"/> (test design 17)
/// and <see cref="PolicyLicenceRules"/> (#291).
/// </summary>
[TestFixture]
public sealed class CatalogSourceTests {

  private string _tree = "";

  [SetUp]
  public void CreateTree() => this._tree = Directory.CreateTempSubdirectory("polypiler-tree-").FullName;

  [TearDown]
  public void DeleteTree() => Directory.Delete(this._tree, true);

  private string Write(string relative, string text = "") {
    var path = Path.Combine(this._tree, relative.Replace('/', Path.DirectorySeparatorChar));
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, text);
    return path;
  }

  /// <summary>A tree with the good catalogue at <c>cat/</c> and the given pin table.</summary>
  private Polypiler.Catalog.Catalog Tree(string? corpus) {
    if (corpus is not null)
      this.Write(Polypiler.Catalog.Catalog.CorpusFile, corpus);
    foreach (var file in Directory.GetFiles(CatalogTesting.Fixture("good"), "*", SearchOption.AllDirectories))
      this.Write("cat/" + Path.GetRelativePath(CatalogTesting.Fixture("good"), file).Replace('\\', '/'), File.ReadAllText(file));
    return CatalogTesting.Load(Path.Combine(this._tree, "cat")).Catalog!;
  }

  private const string Corpus = "schema: 1\nrepositories:\n  - name: Hawkynt/Hawkynt.github.io\n    commit: b3a8a8e92cbca83475986391c3cac56f0b185d29\n  - commit: nameless\n";

  private static CatalogEntry Entry(Polypiler.Catalog.Catalog catalog, string id) => catalog.Find(AlgorithmId.Parse(id))!;

  [Test]
  public void ASourceOfTheTree_ResolvesUnderTheTreeRoot() {
    var catalog = this.Tree(Corpus);
    var file = this.Write("tests/fixtures/catalog/model/src/sum32.cs");
    Assert.That(catalog.TreeRoot, Is.EqualTo(this._tree));
    Assert.That(catalog.ResolveSource(Entry(catalog, "demo.arithmetic.sum32")), Is.EqualTo(file));
    Assert.That(catalog.ResolveSource(Entry(catalog, "demo.arithmetic.sum32"), "wrapping"), Is.EqualTo(file));
  }

  [Test]
  public void APinnedSource_ResolvesIntoTheCorpusWorkspace_OrToNull() {
    var catalog = this.Tree(Corpus);
    var adler = Entry(catalog, "checksum.adler32");
    Assert.That(catalog.ResolveSource(adler), Is.Null);
    var file = this.Write("corpus/upstream/Hawkynt/Hawkynt.github.io@b3a8a8e92cbca83475986391c3cac56f0b185d29/Cipher/algorithms/checksum/adler.js");
    Assert.That(catalog.ResolveSource(adler), Is.EqualTo(file));
  }

  [Test]
  public void AnUnknownVariant_IsRefused() {
    var catalog = this.Tree(Corpus);
    Assert.That(() => catalog.ResolveSource(Entry(catalog, "checksum.adler32"), "fast"), Throws.ArgumentException.With.Message.Contains("has no variant 'fast'"));
  }

  [TestCase(null)]
  [TestCase("not: [yaml")]
  [TestCase("- a list\n")]
  [TestCase("schema: 1\n")]
  [TestCase("repositories: 5\n")]
  [TestCase("repositories:\n  - just text\n  - name: [1]\n")]
  public void WithoutAUsablePinTable_EverySourceBelongsToTheTree(string? corpus) {
    var catalog = this.Tree(corpus);
    Assert.That(catalog.TreeRoot, Is.EqualTo(this._tree));
    var file = this.Write("Cipher/algorithms/checksum/adler.js");
    Assert.That(catalog.ResolveSource(Entry(catalog, "checksum.adler32")), Is.EqualTo(file));
  }

  [Test]
  public void TheRepositoryItself_IsATree() {
    var good = CatalogTesting.Good();
    Assert.That(good.TreeRoot, Is.EqualTo(PrototypeFixture.RepositoryRoot));
    Assert.That(good.ResolveSource(Entry(good, "demo.arithmetic.sum32")), Is.EqualTo(Path.Combine(CatalogTesting.Fixtures, "src", "sum32.cs")));
  }

  /// <summary>Test design 17: the variable, an ancestor's catalogue, the base directory's, none.</summary>
  [Test]
  public void TheLocator_FollowsItsPrecedence() {
    var deep = Directory.CreateDirectory(Path.Combine(this._tree, "a", "b")).FullName;
    var shipped = Directory.CreateDirectory(Path.Combine(this._tree, "app")).FullName;
    Assert.That(CatalogLocator.Find(null, deep, shipped), Is.Null);
    var baseIndex = this.Write("app/catalog/index.json");
    Assert.That(CatalogLocator.Find("", deep, shipped), Is.EqualTo(baseIndex));
    var ancestor = this.Write("a/catalog/index.json");
    Assert.That(CatalogLocator.Find(null, deep, shipped), Is.EqualTo(ancestor));
    Assert.That(CatalogLocator.Find("/elsewhere", deep, shipped), Is.EqualTo("/elsewhere"));
    Assert.That(() => CatalogLocator.Find(null, null!, shipped), Throws.ArgumentNullException);
    Assert.That(() => CatalogLocator.Find(null, deep, null!), Throws.ArgumentNullException);
  }

  [Test, NonParallelizable]
  public void TheDefaultLocator_ReadsTheEnvironment() {
    var before = Environment.GetEnvironmentVariable(CatalogLocator.Variable);
    try {
      Environment.SetEnvironmentVariable(CatalogLocator.Variable, "/from/env");
      Assert.That(CatalogLocator.Default(), Is.EqualTo("/from/env"));
    } finally {
      Environment.SetEnvironmentVariable(CatalogLocator.Variable, before);
    }
  }

  [TestCase("MIT", LicenceStanding.Allowed, false)]
  [TestCase("GPL-3.0-only", LicenceStanding.Allowed, true)]
  [TestCase("MIT OR GPL-3.0-only", LicenceStanding.Allowed, false)]
  [TestCase("MIT AND GPL-3.0-only", LicenceStanding.Allowed, true)]
  [TestCase("LGPL-3.0-or-later", LicenceStanding.Allowed, false)]
  [TestCase("GPL-2.0-only", LicenceStanding.ReferenceOnly, false)]
  [TestCase("LicenseRef-NoRedistribution", LicenceStanding.Denied, false)]
  [TestCase("MIT AND", LicenceStanding.Unparsable, false)]
  public void ThePolicy_AsTheCatalogueAsksIt(string expression, LicenceStanding standing, bool gpl) {
    Assert.That(CatalogTesting.Rules.Standing(expression), Is.EqualTo(standing));
    Assert.That(CatalogTesting.Rules.RequiresGpl(expression), Is.EqualTo(gpl));
  }

  [Test]
  public void ThePolicyAdapter_RefusesNull() {
    Assert.That(() => new PolicyLicenceRules(null!), Throws.ArgumentNullException);
    Assert.That(() => CatalogTesting.Rules.Standing(null!), Throws.ArgumentNullException);
    Assert.That(() => CatalogTesting.Rules.RequiresGpl(null!), Throws.ArgumentNullException);
  }

}
