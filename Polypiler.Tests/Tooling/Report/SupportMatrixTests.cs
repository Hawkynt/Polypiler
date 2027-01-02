using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling;
using Polypiler.Tooling.Report;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Tooling.Report;

/// <summary><c>polypiler-tooling report support-matrix</c>: the files of <c>docs/support</c>, their agreement with the executable, and the tables of the README.</summary>
[TestFixture]
public sealed class SupportMatrixTests {

  private static readonly ShowcaseTarget[] _targets = [new("go", ["go1.18", "go1.27"]), new("basic", ["net/9", "net/10", "vba/6"]), new("many", ["a", "b", "c", "d", "e"])];

  private const string Marks = "# X\n<!-- status:start -->\n<!-- status:end -->\n<!-- support-languages:start -->\n<!-- support-languages:end -->\n<!-- support-formats:start -->\n<!-- support-formats:end -->\n<!-- quick-start-output:start -->\n<!-- quick-start-output:end -->\n";

  private string _directory = "";
  private int _translation;
  private int _listing;

  [SetUp]
  public void CreateDirectory() {
    (this._translation, this._listing) = (0, 0);
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-support-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(this._directory, SupportMatrixCommand.Directory));
    File.WriteAllText(this.At("polypiler"), "stub");
    Directory.CreateDirectory(this.At("docs/corpus"));
    File.WriteAllText(this.At(SupportMatrixCommand.Capabilities), File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, SupportMatrixCommand.Capabilities)));
    foreach (var (path, _, _) in ReadmeStatus.Corpora)
      File.WriteAllText(this.At(path), "## Summary\n\n| go | 4 | 4 | 4 | 3 |\n");
  }

  [TearDown]
  public void DeleteDirectory() => Directory.Delete(this._directory, true);

  private string At(string path) => Path.Combine(this._directory, path);

  private static SupportRow Row(string id, string sources = "", string targets = "", string writes = "partial", int order = 10, string table = "languages")
    => new(id, id.ToUpperInvariant(), table, order, "1.0", "partial", writes, sources.Split(' ', StringSplitOptions.RemoveEmptyEntries), targets.Split(' ', StringSplitOptions.RemoveEmptyEntries));

  private static string Text(string id, string sources, string targets) => $"---\nname: {id}\ntable: languages\norder: 10\ndialect: any\nreads: partial\nwrites: partial\nsources: {sources}\ntargets: {targets}\n---\n\n# {id}\n";

  private void Write(string id, string text) => File.WriteAllText(this.At($"{SupportMatrixCommand.Directory}/{id}.md"), text);

  private (int ExitCode, string Output, string Error) Run(params string[] args) {
    var (output, error) = (new StringWriter(), new StringWriter());
    var code = SupportMatrixCommand.Run([.. args, "--polypiler", "polypiler"], output, error, this._directory, new Executable(this._translation, this._listing));
    return (code, output.ToString(), error.ToString());
  }

  private sealed class Executable(int translation = 0, int listing = 0) : IProcessRunner {

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      if (!argv.Contains("translate"))
        return listing != 0 && argv[^1] == "--sources" ? new(Math.Max(listing, 0), "", "no list", listing < 0) : Listed(argv);

      File.WriteAllText(Path.Combine(argv[^1], "adler32.go"), "package adler32\r\n");
      return new(Math.Max(translation, 0), "", "no luck", translation < 0);
    }

    private static ProcessResult Listed(IReadOnlyList<string> argv)
      => new(0, argv[^1] == "--sources" ? "[\"go\"]" : "[{\"backend\":\"go\",\"profiles\":[\"go1.18\",\"go1.27\"]}]", "", false);

  }

  [Test]
  public void AFile_GivesItsRow() {
    var problems = new List<string>();
    var row = SupportRow.Parse("go", "go.md", Text("Go", "go", "go many").ReplaceLineEndings("\r\n"), problems);
    Assert.That(problems, Is.Empty);
    Assert.That((row!.Id, row.Name, row.Order, row.Reads, row.Sources.Single(), row.Targets.Count), Is.EqualTo(("go", "Go", 10, "partial", "go", 2)));
  }

  [TestCase("no metadata", "does not open with metadata")]
  [TestCase("---\nname: Go\n---\n", "lacks 'table'")]
  [TestCase("---\ncolour: red\n---\n", "unknown metadata line 'colour: red'")]
  [TestCase("---\nname: A\nname: B\n---\n", "gives 'name' more than once")]
  public void AWrongFile_IsRefused(string text, string reason) {
    var problems = new List<string>();
    Assert.That(SupportRow.Parse("go", "go.md", text, problems), Is.Null);
    Assert.That(problems, Has.Some.Contains(reason).And.Some.Contains("'go.md'"));
  }

  [TestCase("table: languages", "table: tongues", "the table 'tongues'")]
  [TestCase("order: 10", "order: first", "the order 'first'")]
  [TestCase("reads: partial", "reads: mostly", "'reads: mostly'")]
  [TestCase("name: Go", "name:", "empty 'name'")]
  public void AWrongValue_IsRefused(string line, string wrong, string reason) {
    var problems = new List<string>();
    Assert.That(SupportRow.Parse("go", "go.md", Text("Go", "go", "go").Replace(line, wrong, StringComparison.Ordinal), problems), Is.Null);
    Assert.That(problems.Single(), Does.Contain(reason));
  }

  [Test]
  public void RowsThatNameEverythingRegistered_Agree()
    => Assert.That(SupportMatrix.Problems([Row("go", "go", "go"), Row("net", "basic", "basic:net/"), Row("vba", "basic", "basic:vba/ many"), Row("chip")], ["go", "basic"], _targets), Is.Empty);

  [Test]
  public void EveryDisagreement_IsNamed() {
    var problems = SupportMatrix.Problems([Row("go", "gone", "gone"), Row("net", "", "basic:net/", "planned")], ["go"], _targets);
    Assert.That(problems, Is.EquivalentTo(new[] {
      "'go' names the source 'gone', which 'translate --from' does not take",
      "'go' names the target 'gone', which 'translate --to' does not take",
      "'net' names a target but says 'writes: planned'",
      "no row names the source 'go'",
      "no row names the target 'go'",
      "no row names the profile 'vba/6' of the target 'basic'",
      "no row names the target 'many'"
    }));
  }

  [Test]
  public void ATable_IsOrderedAndLinksItsFiles() {
    var table = SupportMatrix.Table([Row("many", "", "many", order: 20), Row("go", "go", "go"), Row("elf", table: "formats"), Row("chip", writes: "planned")], "languages", _targets, "docs/support");
    Assert.That(table.Split('\n')[2..], Is.EqualTo(new[] {
      "| [CHIP](docs/support/chip.md) | 1.0 | ⚠️ | — |  |",
      "| [GO](docs/support/go.md) | 1.0 | ⚠️ | ⚠️ | `go1.18`, `go1.27` |",
      "| [MANY](docs/support/many.md) | 1.0 | ⚠️ | ⚠️ | `a` … `e` (5) |",
      ""
    }));
  }

  [Test]
  public void ABlock_IsReplacedBetweenItsMarks() {
    const string document = "a\n<!-- x:start -->\nold\n<!-- x:end -->\nb\n";
    Assert.That(SupportMatrix.Replace(document, "x", "new\n"), Is.EqualTo("a\n<!-- x:start -->\nnew\n<!-- x:end -->\nb\n"));
    Assert.That(SupportMatrix.Replace(document, "y", ""), Is.Null);
    Assert.That(SupportMatrix.Replace(document + document, "x", ""), Is.Null);
    Assert.That(SupportMatrix.Content(document, "x"), Is.EqualTo("old\n"));
    Assert.That(SupportMatrix.Content("<!-- x:end -->\n<!-- x:start -->\n", "x"), Is.Null, "the end stands before the start");
    Assert.That(SupportMatrix.Content(document + "<!-- x:end -->\n", "x"), Is.Null, "the end stands twice");
  }

  [Test]
  public void TheCommand_WritesTheReadmeOnceAndCheckLeavesItAlone() {
    this.Write("go", Text("Go", "go", "go"));
    File.WriteAllText(this.At("README.md"), Marks);
    Assert.That(this.Run("--check"), Is.EqualTo((0, "docs/support: 1 files agree with polypiler, README.md claims nothing beyond its sources" + Environment.NewLine, "")));
    Assert.That(File.ReadAllText(this.At("README.md")), Is.EqualTo(Marks), "a stale README is no error, the refresh writes it");
    Assert.That(this.Run().Output, Does.StartWith("README.md written"));
    Assert.That(File.ReadAllText(this.At("README.md")), Does.Contain("| [Go](docs/support/go.md) | any | ⚠️ | ⚠️ | `go1.18`, `go1.27` |"));
    Assert.That(File.ReadAllText(this.At("README.md")), Does.Contain("| `csharp` | `go` | planned | 3 of 4 [CompressionWorkbench](docs/corpus/compression.md), 3 of 4 [PNGCrushCS](docs/corpus/images.md) |")
      .And.Contain("```go\npackage adler32\n```\n<!-- quick-start-output:end -->"));
    Assert.That(this.Run().Output, Does.StartWith("README.md unchanged"));
    Assert.That(this.Run("--check").ExitCode, Is.Zero);
  }

  [Test]
  public void TheCommand_RefusesWhatIsWrong() {
    File.WriteAllText(this.At("README.md"), "no marks\n");
    this.Write("go", Text("Go", "go", "go"));
    Assert.That(this.Run().Error, Does.Contain("PLY0091").And.Contain("marks of 'status'"));
    this.Write("go", Text("Go", "", "go"));
    Assert.That(this.Run("--check").ExitCode, Is.EqualTo(1));
    Assert.That(this.Run("--check").Error, Does.Contain("no row names the source 'go'"));
    Assert.That(this.Run("--check", "--check").ExitCode, Is.EqualTo(2));
    Assert.That(this.Run("--nonsense").ExitCode, Is.EqualTo(2));
  }

  [Test]
  public void Check_RefusesAClaimAndWritesNothing() {
    this.Write("go", Text("Go", "go", "go"));
    var claimed = Marks.Replace("<!-- support-languages:end -->", "| a | b | c | d | e |\n| - | - | - | - | - |\n| [Go](docs/support/go.md) | any | ✅ | ⚠️ | |\n<!-- support-languages:end -->", StringComparison.Ordinal);
    File.WriteAllText(this.At("README.md"), claimed);
    var (exitCode, output, error) = this.Run("--check");
    Assert.That((exitCode, output), Is.EqualTo((1, "")));
    Assert.That(error, Does.Contain("PLY0061").And.Contain("Go is shown with ✅ but 'docs/support/go.md' says 'reads: partial'"));
    Assert.That(File.ReadAllText(this.At("README.md")), Is.EqualTo(claimed));
  }

  [TestCase(3)]
  [TestCase(-1)]
  public void AQuickStartThatDoesNotTranslate_LeavesTheReadme(int translation) {
    this._translation = translation;
    this.Write("go", Text("Go", "go", "go"));
    File.WriteAllText(this.At("README.md"), Marks);
    Assert.That(this.Run().Error, Does.Contain("PLY0091").And.Contain("no luck"));
    Assert.That(File.ReadAllText(this.At("README.md")), Is.EqualTo(Marks));
  }

  [TestCase(3)]
  [TestCase(-1)]
  public void AnExecutableThatListsNothing_IsNamed(int listing) {
    this._listing = listing;
    Assert.That(this.Run("--check").Error, Does.Contain("PLY0091").And.Contain("targets --sources failed").And.Contain("no list"));
  }

  [Test]
  public void WithoutTheFilesOrTheExecutable_NothingIsWritten() {
    File.Delete(this.At("polypiler"));
    Assert.That(this.Run().Error, Does.Contain("could not locate the built polypiler executable"));
    Directory.Delete(this.At(SupportMatrixCommand.Directory), true);
    Assert.That(this.Run().Error, Does.Contain("'docs/support' does not exist"));
  }

  [Test]
  public void AReadmeWithoutBlocks_ClaimsNothing() {
    var (report, counts) = SupportMatrixCommand.Evidence(this._directory);
    Assert.That(SupportMatrixCommand.Claims("no marks\n", [], report, counts), Is.Empty);
  }

  [TestCase(SupportMatrixCommand.Capabilities, "{}")]
  [TestCase("docs/corpus/images.md", "# nothing\n")]
  [TestCase("docs/corpus/images.md", null)]
  public void ASourceThatCannotBeRead_IsNamed(string path, string? text) {
    this.Write("go", Text("Go", "go", "go"));
    File.WriteAllText(this.At("README.md"), Marks);
    File.Delete(this.At(path));
    if (text is not null)
      File.WriteAllText(this.At(path), text);
    var (exitCode, _, error) = this.Run("--check");
    Assert.That(exitCode, Is.EqualTo(1));
    Assert.That(error, Does.Contain("PLY0091").And.Contain("cannot be held against its sources"));
  }

  [TestCase("| [GO](s/go.md) | 1 \\| 2 | ⚠️ | ⚠️ | `a` |", null)]
  [TestCase("| [GO](s/go.md) | 1 | — | — |  |", null)]
  [TestCase("| [GO](s/go.md) | 1 | ✅ | ⚠️ |  |", "GO is shown with ✅ but 's/go.md' says 'reads: partial'")]
  [TestCase("| [GO](s/go.md) | 1 | ⚠️ | ✅ |  |", "GO is shown with ✅ but 's/go.md' says 'writes: partial'")]
  [TestCase("| [GO](s/og.md) | 1 | — | — |  |", "[GO](s/og.md) has no file under 's'")]
  [TestCase("| [GO](s/go.md) | 1 | yes | — |  |", "cannot be read")]
  [TestCase("| [GO](s/go.md) | 1 | — | yes |  |", "cannot be read")]
  [TestCase("| [GO](s/go.md) | 1 | — | — |", "cannot be read")]
  public void AMark_MayNotSayMoreThanItsFile(string row, string? problem) {
    var problems = SupportMatrix.Claims("| head |\n| --- |\n" + row + "\n", [Row("go")], "s");
    Assert.That(problems, problem is null ? Is.Empty : Has.Exactly(1).Contains(problem));
  }

  /// <summary>The files of the repository describe what the executable of this build translates.</summary>
  [Test]
  public void TheRepository_AgreesWithItsExecutable() {
    var problems = new List<string>();
    var rows = Directory.GetFiles(Path.Combine(PrototypeFixture.RepositoryRoot, SupportMatrixCommand.Directory), "*.md")
      .Select(file => SupportRow.Parse(Path.GetFileNameWithoutExtension(file), Path.GetFileName(file), File.ReadAllText(file), problems)).OfType<SupportRow>().ToArray();
    var targets = Polypiler.Cli.TranslateCommand.SupportedTargets().Select(target => new ShowcaseTarget(target.Backend, target.Profiles)).ToArray();
    problems.AddRange(SupportMatrix.Problems(rows, Polypiler.Cli.TranslateCommand.SupportedSources(), targets));
    Assert.That(problems, Is.Empty, "describe the language in its file under docs/support");
  }

}
