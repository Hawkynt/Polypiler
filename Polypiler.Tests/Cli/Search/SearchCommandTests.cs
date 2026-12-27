using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Catalog;
using Polypiler.Cli;
using Polypiler.Cli.Search;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Cli.Search;

/// <summary><c>polypiler search</c> (#636) through <see cref="Program.Run(System.Collections.Generic.IReadOnlyList{string}, TextWriter, TextWriter, CommandRegistry, string)"/>, in the repository.</summary>
[TestFixture]
public sealed class SearchCommandTests {

  private const string Catalog = "tests/fixtures/cli/search/catalog";

  private static (int Exit, string Output, string Error) Run(params string[] args) {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exit = Program.Run(args, output, error, Program.CreateRegistry(), PrototypeFixture.RepositoryRoot);
    return (exit, output.ToString(), error.ToString());
  }

  private static (int Exit, string Output, string Error) Search(params string[] args) => Run(["search", .. args, "--catalog", Catalog]);

  [Test]
  public void ANameFindsItsId() {
    var run = Search("Floyd-Steinberg", "--language", "rust");
    Assert.That((run.Exit, run.Output, run.Error), Is.EqualTo((0, "color.dithering.floyd-steinberg  Floyd-Steinberg dithering  [csharp → rust, perl]\n1 result(s)\n", "")));
  }

  [Test]
  public void AnEntryWithoutVerifiedTargets_ShowsADash()
    => Assert.That(Search("fletcher").Output, Is.EqualTo("checksum.fletcher16  Fletcher-16  [javascript → -]\n1 result(s)\n"));

  [Test]
  public void NoMatch_IsAnAnswer() {
    var run = Search("blowfish");
    Assert.That((run.Exit, run.Output, run.Error), Is.EqualTo((0, "no algorithm matches 'blowfish'\n", "")));
  }

  [Test]
  public void Row6_Json() {
    var run = Search("--format", "json", "checksum");
    Assert.That(run.Exit, Is.EqualTo(0), run.Error);
    var root = JsonNode.Parse(run.Output)!;
    Assert.That((string?)root["query"], Is.EqualTo("checksum"));
    var results = root["results"]!.AsArray();
    Assert.That(results, Has.Count.EqualTo(3));
    Assert.That(results.Select(result => (int)result!["score"]!), Is.EqualTo(new[] { 50, 50, 10 }));
    Assert.That(results[0]!.ToJsonString(), Is.EqualTo("""{"id":"checksum.adler32","title":"Adler-32","source":"javascript","targets":["csharp"],"score":50}"""));
    Assert.That(run.Output, Does.Not.Contain("\r"));
  }

  [TestCase("1", 1)]
  [TestCase("1000", 3)]
  public void Row7_TheLimitWithinItsRange(string limit, int hits)
    => Assert.That(Search("checksum", "--limit", limit).Output, Does.EndWith($"{hits} result(s)\n"));

  [TestCase("0")]
  [TestCase("1001")]
  [TestCase("ten")]
  public void Row7_TheLimitOutsideItsRange_IsPly0003(string limit) {
    var run = Search("checksum", "--limit", limit);
    Assert.That((run.Exit, run.Output), Is.EqualTo((2, "")));
    Assert.That(run.Error, Does.Contain($"error PLY0003: '--limit' must be a whole number from 1 to 1000, not '{limit}'"));
  }

  [Test]
  public void Row10_AnEmptyCatalogue_HasNoHit() {
    var directory = Directory.CreateTempSubdirectory("polypiler-search-").FullName;
    try {
      File.WriteAllText(Path.Combine(directory, CatalogLoader.IndexFile), "{\"schemaVersion\":1,\"entries\":[]}");
      var run = Run("search", "adler", "--catalog", directory);
      Assert.That((run.Exit, run.Output), Is.EqualTo((0, "no algorithm matches 'adler'\n")));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  [Test]
  public void Row12_AQueryWithoutLettersOrDigits_IsPly0003() {
    var run = Run("search", "--catalog", Catalog, "--", "-.-");
    Assert.That((run.Exit, run.Output), Is.EqualTo((2, "")));
    Assert.That(run.Error, Does.Contain("error PLY0003: the query must contain at least one letter or digit"));
  }

  [Test]
  public void Row13_AMissingCatalogue_IsPly0018() {
    var run = Run("search", "adler", "--catalog", "tests/fixtures/cli/search/absent");
    Assert.That((run.Exit, run.Output), Is.EqualTo((1, "")));
    Assert.That(run.Error, Does.Contain("error PLY0018: catalogue index 'tests/fixtures/cli/search/absent' not found"));
  }

  [Test]
  public void Row14_AnInvalidCatalogue_IsPly0018() {
    var run = Run("search", "adler", "--catalog", "tests/fixtures/cli/search/broken");
    Assert.That(run.Exit, Is.EqualTo(1));
    Assert.That(run.Error, Does.Contain("error PLY0018: catalogue index 'tests/fixtures/cli/search/broken' is not valid: "));
  }

  [Test]
  public void AnIndexFileNamedDirectly_IsRead()
    => Assert.That(Run("search", "adler", "--catalog", Catalog + "/index.json").Output, Does.StartWith("checksum.adler32  Adler-32"));

  [Test]
  public void Row15_AnUnknownLanguage_IsPly0003() {
    var run = Search("checksum", "--language", "klingon");
    Assert.That(run.Exit, Is.EqualTo(2));
    Assert.That(run.Error, Does.Contain("error PLY0003: unknown language 'klingon'"));
  }

  [Test, NonParallelizable]
  public void WithoutCatalogOption_TheLocatorDecides() {
    var directory = Directory.CreateTempSubdirectory("polypiler-search-").FullName;
    var before = Environment.GetEnvironmentVariable(CatalogLocator.Variable);
    try {
      Environment.SetEnvironmentVariable(CatalogLocator.Variable, Path.Combine(directory, "nowhere"));
      using var output = new StringWriter();
      using var error = new StringWriter();
      var exit = Program.Run(["search", "adler"], output, error, Program.CreateRegistry(), directory);
      Assert.That(exit, Is.EqualTo(1));
      Assert.That(error.ToString(), Does.Contain("not found"));
    } finally {
      Environment.SetEnvironmentVariable(CatalogLocator.Variable, before);
      Directory.Delete(directory, true);
    }
  }

  [Test, NonParallelizable]
  public void WithoutCatalogOption_TheCatalogueOfTheWorkingDirectoryIsRead() {
    var directory = Directory.CreateTempSubdirectory("polypiler-search-").FullName;
    var before = Environment.GetEnvironmentVariable(CatalogLocator.Variable);
    try {
      Environment.SetEnvironmentVariable(CatalogLocator.Variable, null);
      Directory.CreateDirectory(Path.Combine(directory, "catalog"));
      File.Copy(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "cli", "search", "catalog", "index.json"), Path.Combine(directory, "catalog", "index.json"));
      using var output = new StringWriter();
      using var error = new StringWriter();
      var exit = Program.Run(["search", "adler"], output, error, Program.CreateRegistry(), directory);
      Assert.That((exit, output.ToString()), Is.EqualTo((0, "checksum.adler32  Adler-32  [javascript → csharp]\n1 result(s)\n")), error.ToString());
    } finally {
      Environment.SetEnvironmentVariable(CatalogLocator.Variable, before);
      Directory.Delete(directory, true);
    }
  }

  [Test]
  public void TheTextAndJsonWriters_CheckTheirArguments() {
    Assert.That(() => SearchCommand.Text(null!, []), Throws.ArgumentNullException);
    Assert.That(() => SearchCommand.Text("a", null!), Throws.ArgumentNullException);
    Assert.That(() => SearchCommand.Json(null!, []), Throws.ArgumentNullException);
    Assert.That(() => SearchCommand.Json("a", null!), Throws.ArgumentNullException);
    Assert.That(() => new SearchCommand().Configure(null!), Throws.ArgumentNullException);
    Assert.That(() => new SearchCommand().Execute(null!, null!), Throws.ArgumentNullException);
    Assert.That(() => CatalogReader.Load("x", null!), Throws.ArgumentNullException);
  }

}
