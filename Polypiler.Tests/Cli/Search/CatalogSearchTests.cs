using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Cli.Search;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Cli.Search;

/// <summary><see cref="CatalogSearch"/> (#636): normalization, matching and ranking over <c>tests/fixtures/cli/search/catalog</c>.</summary>
[TestFixture]
public sealed class CatalogSearchTests {

  internal static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "cli", "search");

  private static readonly Lazy<Polypiler.Catalog.Catalog> _catalog = new(() => {
    var loaded = CatalogLoader.Load(Path.Combine(Fixtures, "catalog"), IndexLicenceRules.Instance);
    Assert.That(loaded.Problems, Is.Empty, string.Join("\n", loaded.Problems));
    return loaded.Catalog!;
  });

  private static string[] Ids(string query, string? language = null, int limit = 20)
    => [.. CatalogSearch.Find(_catalog.Value.Entries, query, language, limit).Select(hit => hit.Id)];

  [TestCase("Floyd-Steinberg", "floydsteinberg")]
  [TestCase("CRC-32", "crc32")]
  [TestCase("  a_b.C ", "abc")]
  [TestCase("-.-", "")]
  [TestCase("Ärger", "ärger")]
  public void Normalize(string text, string expected) => Assert.That(CatalogSearch.Normalize(text), Is.EqualTo(expected));

  [Test]
  public void Terms_AreSplitAtWhiteSpaceNormalizedAndEmptyOnesDropped()
    => Assert.That(CatalogSearch.Terms(" zlib\tCRC  -.- "), Is.EqualTo(new[] { "zlib", "crc" }));

  [Test]
  public void Row1_ANameWithALanguage() {
    var hit = CatalogSearch.Find(_catalog.Value.Entries, "Floyd-Steinberg", "rust", 20).Single();
    Assert.That(hit, Is.EqualTo(hit with { Id = "color.dithering.floyd-steinberg", Title = "Floyd-Steinberg dithering", Source = "csharp", Score = 50 }));
    Assert.That(hit.Targets, Is.EqualTo(new[] { "rust", "perl" }));
  }

  [TestCase("adler32", "checksum.adler32", 50)]
  [TestCase("redundancy", "hash.crc32", 30)]
  [TestCase("diffusion", "color.dithering.floyd-steinberg", 20)]
  [TestCase("image", "color.dithering.floyd-steinberg", 10)]
  [TestCase("hash.crc32", "hash.crc32", 100)]
  public void Row2And3_EachFieldScores(string query, string id, int score) {
    var hit = CatalogSearch.Find(_catalog.Value.Entries, query, null, 20)[0];
    Assert.That((hit.Id, hit.Score), Is.EqualTo((id, score)));
  }

  [TestCase("floyd steinberg")]
  [TestCase("FLOYDSTEINBERG")]
  [TestCase("Floyd_Steinberg")]
  public void Row4_CaseAndPunctuation(string query) => Assert.That(Ids(query), Is.EqualTo(new[] { "color.dithering.floyd-steinberg" }));

  [TestCase("csharp", 1)]
  [TestCase("rust", 1)]
  [TestCase("kotlin", 0)]
  [TestCase("javascript", 0)]
  public void Row5_TheLanguageIsTheSourceOrAVerifiedTarget(string language, int hits) => Assert.That(Ids("dithering", language), Has.Length.EqualTo(hits));

  [Test]
  public void ATargetBelowVerified_IsNoTarget() {
    var fletcher = CatalogSearch.Find(_catalog.Value.Entries, "fletcher", null, 20).Single();
    Assert.That(fletcher.Targets, Is.Empty);
    Assert.That(Ids("fletcher", "csharp"), Is.Empty);
  }

  [Test]
  public void Row7_TheLimit() {
    Assert.That(Ids("checksum", limit: 1), Is.EqualTo(new[] { "checksum.adler32" }));
    Assert.That(Ids("checksum", limit: 1000), Has.Length.EqualTo(3));
    Assert.That(() => CatalogSearch.Find(_catalog.Value.Entries, "checksum", null, 0), Throws.TypeOf<ArgumentOutOfRangeException>());
  }

  [Test]
  public void Row8_NoHit() => Assert.That(Ids("blowfish"), Is.Empty);

  [Test]
  public void Row9_AOneCharacterTerm_IsRankedLikeAnyOther()
    => Assert.That(Ids("a"), Is.EqualTo(new[] { "checksum.adler32", "hash.crc32", "color.dithering.floyd-steinberg" }));

  [Test]
  public void Row10_AnEmptyCatalogue_HasNoHit() => Assert.That(CatalogSearch.Find([], "adler", null, 20), Is.Empty);

  [Test]
  public void Row11_ATieOnScore_IsOrderedById() {
    var hits = CatalogSearch.Find(_catalog.Value.Entries, "checksum", null, 20);
    Assert.That(hits.Select(hit => (hit.Id, hit.Score)), Is.EqualTo(new[] { ("checksum.adler32", 50), ("checksum.fletcher16", 50), ("hash.crc32", 10) }));
    Assert.That(CatalogSearch.Find(_catalog.Value.Entries.Reverse(), "checksum", null, 20), Is.EqualTo(hits).Using<SearchHit>((left, right) => left.Id == right.Id && left.Score == right.Score));
  }

  [Test]
  public void EveryTermMustMatch_AndScoresAdd() {
    var hit = CatalogSearch.Find(_catalog.Value.Entries, "zlib crc", null, 20).Single();
    Assert.That((hit.Id, hit.Score), Is.EqualTo(("hash.crc32", 60)));
  }

  [Test]
  public void Row12_AQueryWithoutLettersOrDigits_MatchesNothing() => Assert.That(Ids("-.-"), Is.Empty);

  /// <summary>
  /// The build runs with invariant globalization (Directory.Build.props), where no other culture can be set; the test
  /// switches to Turkish where the runtime has it, and holds the dotted and dotless I to the invariant mapping either way.
  /// </summary>
  [Test]
  public void Row16_TheMachinesCulture_ChangesNothing() {
    var before = CultureInfo.CurrentCulture;
    var expected = Ids("dithering");
    try {
      try {
        CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
      } catch (CultureNotFoundException) {
        // Invariant globalization: the current culture stays the invariant one.
      }

      Assert.That((Ids("DITHERING"), Ids("CHECKSUM ZLIB"), CatalogSearch.Normalize("DITHERING")), Is.EqualTo((expected, new[] { "checksum.adler32", "hash.crc32" }, "dithering")));
    } finally {
      CultureInfo.CurrentCulture = before;
    }
  }

  [Test]
  public void Language_DropsThePrefixOfASpecReference() {
    Assert.That((CatalogSearch.Language("LANGUAGES.csharp"), CatalogSearch.Language("rust")), Is.EqualTo(("csharp", "rust")));
    Assert.That(() => CatalogSearch.Language(null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Arguments_AreChecked() {
    Assert.That(() => CatalogSearch.Normalize(null!), Throws.ArgumentNullException);
    Assert.That(() => CatalogSearch.Terms(null!), Throws.ArgumentNullException);
    Assert.That(() => CatalogSearch.Verified(null!), Throws.ArgumentNullException);
    Assert.That(() => CatalogSearch.Find(null!, "a", null, 1), Throws.ArgumentNullException);
    Assert.That(() => CatalogSearch.Find([], null!, null, 1), Throws.ArgumentNullException);
  }

  [Test]
  public void TheLicenceRulesOfTheCommand_TrustTheIndex()
    => Assert.That((IndexLicenceRules.Instance.Standing("GPL-2.0-only"), IndexLicenceRules.Instance.RequiresGpl("GPL-3.0-only")), Is.EqualTo((LicenceStanding.Allowed, false)));

}
