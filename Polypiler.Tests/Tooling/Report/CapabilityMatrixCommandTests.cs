using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling;
using Polypiler.Tooling.Report;
using static Polypiler.Tests.Tooling.Report.CapabilityMatrixFixtures;

namespace Polypiler.Tests.Tooling.Report;

/// <summary>
/// <c>polypiler-tooling report capability-matrix</c> in process, in a scratch directory of its own
/// (#182): writing, <c>--check</c>, the committed page of the repository, and every refusal with its
/// code and exit code.
/// </summary>
[TestFixture]
public sealed class CapabilityMatrixCommandTests {

  private static readonly string _newLine = Environment.NewLine;

  private string _directory = "";

  [SetUp]
  public void CreateDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-capmatrix-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteDirectory() {
    if (Directory.Exists(this._directory))
      Directory.Delete(this._directory, true);
  }

  private string At(string path) => Path.Combine(this._directory, path);

  private void Fixture(string name) => File.Copy(PathOf(name), this.At(name + ".capabilities.json"));

  private (int ExitCode, string Output, string Error) Run(params string[] args) {
    var (output, error) = (new StringWriter(), new StringWriter());
    var exitCode = CapabilityMatrixCommand.Run(args, output, error, this._directory);
    return (exitCode, output.ToString(), error.ToString());
  }

  private (int ExitCode, string Output, string Error) Generate(string name, params string[] extra)
    => this.Run(["--report", name + ".capabilities.json", "--out", "index.html", .. extra]);

  /// <summary>Scenario "The report is rendered as a source-by-target grid", through the command.</summary>
  [Test]
  public void FourLanguages_AreWritten() {
    this.Fixture("four-languages");
    Assert.That(this.Generate("four-languages"), Is.EqualTo((0, $"wrote index.html: 4 languages, 16 cells, 2 pairs with evidence{_newLine}", "")));
    var page = CapabilityMatrixPage.Parse(File.ReadAllText(this.At("index.html")));
    Assert.That((page.Cell("csharp", "javascript").Value, page.Cell("javascript", "csharp").Value), Is.EqualTo(("verified", "compiled")));
    Assert.That(Directory.GetFiles(this._directory), Has.Length.EqualTo(2), "no temporary file is left");
  }

  /// <summary>Test design 2: the up-to-date page passes the check and nothing is written.</summary>
  [Test]
  public void AnUpToDatePage_PassesTheCheck() {
    this.Fixture("one-language");
    this.Generate("one-language");
    var written = File.GetLastWriteTimeUtc(this.At("index.html"));
    Assert.That(this.Generate("one-language", "--check"), Is.EqualTo((0, $"index.html up to date: 1 language, 1 cell, 0 pairs with evidence{_newLine}", "")));
    Assert.That(File.GetLastWriteTimeUtc(this.At("index.html")), Is.EqualTo(written));
  }

  /// <summary>A page checked out with CRLF line ends is still up to date.</summary>
  [Test]
  public void APageWithCrLf_IsUpToDate() {
    this.Fixture("one-language");
    this.Generate("one-language");
    File.WriteAllText(this.At("index.html"), File.ReadAllText(this.At("index.html")).Replace("\n", "\r\n", StringComparison.Ordinal));
    Assert.That(this.Generate("one-language", "--check").ExitCode, Is.Zero);
  }

  /// <summary>Test design 2 on the repository: its report renders and the committed page is current.</summary>
  [Test]
  public void TheRepositoryPage_IsUpToDate() {
    var (output, error) = (new StringWriter(), new StringWriter());
    var exitCode = CapabilityMatrixCommand.Run(["--check"], output, error, PrototypeFixture.RepositoryRoot);
    Assert.That((exitCode, error.ToString()), Is.EqualTo((0, "")), "run 'polypiler-tooling report capability-matrix' and commit docs/capabilities/index.html");
    Assert.That(output.ToString(), Does.StartWith($"{CapabilityMatrixCommand.DefaultOut} up to date: "));
  }

  /// <summary>Test design 13 and scenario "An unbacked claim is not rendered".</summary>
  [Test]
  public void AnUnbackedClaim_IsRefusedAndNothingIsWritten() {
    this.Fixture("unbacked");
    var (exitCode, output, error) = this.Generate("unbacked");
    Assert.That((exitCode, output), Is.EqualTo((1, "")));
    Assert.That(error, Is.EqualTo($"polypiler-tooling: error PLY0061: unbacked.capabilities.json: pair kotlin/jvm17 -> perl/5.36 claims 'verified' without evidence{_newLine}"));
    Assert.That(File.Exists(this.At("index.html")), Is.False);
  }

  /// <summary>A claim with a reference but no fixture is unbacked too.</summary>
  [Test]
  public void AClaimWithoutFixtures_IsUnbacked() {
    File.WriteAllText(this.At("zero.capabilities.json"), File.ReadAllText(PathOf("four-languages")).ReplaceLineEndings("\n")
      .Replace("\"state\": \"compiled\",\n      \"fixtures\": 1", "\"state\": \"compiled\",\n      \"fixtures\": 0", StringComparison.Ordinal));
    var (exitCode, _, error) = this.Generate("zero");
    Assert.That((exitCode, error), Is.EqualTo((1, $"polypiler-tooling: error PLY0061: zero.capabilities.json: pair javascript/es2022 -> csharp/net10 claims 'compiled' without evidence{_newLine}")));
  }

  /// <summary>A claim whose fixture count is no number or is missing is unbacked too.</summary>
  [TestCase("\"fixtures\": \"one\"")]
  [TestCase("\"samples\": 1")]
  public void AClaimWithoutACount_IsUnbacked(string replacement) {
    File.WriteAllText(this.At("odd.capabilities.json"), File.ReadAllText(PathOf("four-languages")).ReplaceLineEndings("\n")
      .Replace("\"state\": \"compiled\",\n      \"fixtures\": 1", "\"state\": \"compiled\",\n      " + replacement, StringComparison.Ordinal));
    Assert.That(this.Generate("odd").Error, Does.Contain("PLY0061: odd.capabilities.json: pair javascript/es2022 -> csharp/net10 claims 'compiled' without evidence"));
  }

  /// <summary>Test design 14: a report the loader rejects for another reason is refused with the loader's problem.</summary>
  [Test]
  public void AReportTheLoaderRejects_IsRefused() {
    File.WriteAllText(this.At("bad.capabilities.json"), File.ReadAllText(PathOf("four-languages")).Replace("\"state\": \"compiled\"", "\"state\": \"flying\"", StringComparison.Ordinal));
    var (exitCode, _, error) = this.Generate("bad");
    Assert.That(exitCode, Is.EqualTo(1));
    Assert.That(error, Does.StartWith("polypiler-tooling: error PLY0040: bad.capabilities.json: /pairs/"));
    Assert.That(File.Exists(this.At("index.html")), Is.False);
  }

  /// <summary>Text that is no JSON is the loader's problem too.</summary>
  [TestCase("{")]
  [TestCase("[]")]
  public void TextThatIsNoReport_IsRefused(string text) {
    File.WriteAllText(this.At("bad.capabilities.json"), text);
    var (exitCode, _, error) = this.Generate("bad");
    Assert.That(exitCode, Is.EqualTo(1));
    Assert.That(error, Does.StartWith("polypiler-tooling: error PLY0040: bad.capabilities.json: "));
  }

  /// <summary>Test design 15 and scenario "A stale page fails the check".</summary>
  [Test]
  public void AStalePage_FailsTheCheckAndIsUnchanged() {
    this.Fixture("four-languages");
    this.Fixture("two-profiles");
    this.Generate("four-languages");
    var before = File.ReadAllText(this.At("index.html"));
    Assert.That(this.Generate("two-profiles", "--check"), Is.EqualTo((1, "", $"polypiler-tooling: error PLY0091: generated document out of date: 'index.html' differs{_newLine}")));
    Assert.That(File.ReadAllText(this.At("index.html")), Is.EqualTo(before));
  }

  /// <summary>Test design 15: a missing page under <c>--check</c>.</summary>
  [Test]
  public void AMissingPage_FailsTheCheck() {
    this.Fixture("four-languages");
    Assert.That(this.Generate("four-languages", "--check"), Is.EqualTo((1, "", $"polypiler-tooling: error PLY0091: generated document out of date: 'index.html' is missing{_newLine}")));
    Assert.That(File.Exists(this.At("index.html")), Is.False);
  }

  /// <summary>Test design 16: a missing report.</summary>
  [Test]
  public void AMissingReport_IsPly0004() {
    Assert.That(this.Generate("absent"), Is.EqualTo((1, "", $"polypiler-tooling: error PLY0004: 'absent.capabilities.json' cannot be read: the file does not exist{_newLine}")));
    Assert.That(this.Run(["--report", "gone/x.json", "--out", "index.html"]).Error, Does.Contain("PLY0004: 'gone/x.json' cannot be read: the file does not exist"));
  }

  /// <summary>A report path that is a directory cannot be read either.</summary>
  [Test]
  public void AReportThatIsADirectory_IsPly0004() {
    Directory.CreateDirectory(this.At("folder"));
    Assert.That(this.Run(["--report", "folder", "--out", "index.html"]).Error, Does.StartWith("polypiler-tooling: error PLY0004: 'folder' cannot be read: "));
  }

  /// <summary>Test design 17: an output in a missing directory.</summary>
  [Test]
  public void AnOutputInAMissingDirectory_IsPly0005() {
    this.Fixture("four-languages");
    var (exitCode, output, error) = this.Run(["--report", "four-languages.capabilities.json", "--out", "missing/index.html"]);
    Assert.That((exitCode, output), Is.EqualTo((1, "")));
    Assert.That(error, Does.StartWith("polypiler-tooling: error PLY0005: the output 'missing/index.html' cannot be written: "));
    Assert.That(Directory.Exists(this.At("missing")), Is.False);
  }

  /// <summary>The defaults are <c>docs/capabilities.json</c> and <c>docs/capabilities/index.html</c>.</summary>
  [Test]
  public void TheDefaults_AreTheRepositoryFiles() {
    Directory.CreateDirectory(this.At("docs/capabilities"));
    File.Copy(PathOf("one-language"), this.At("docs/capabilities.json"));
    Assert.That(this.Run(), Is.EqualTo((0, $"wrote docs/capabilities/index.html: 1 language, 1 cell, 0 pairs with evidence{_newLine}", "")));
    Assert.That(File.Exists(this.At("docs/capabilities/index.html")), Is.True);
  }

  /// <summary>Equal reports give byte-identical pages, through the command.</summary>
  [Test]
  public void TwoRuns_WriteIdenticalBytes() {
    this.Fixture("two-profiles");
    this.Generate("two-profiles");
    var first = File.ReadAllBytes(this.At("index.html"));
    this.Generate("two-profiles");
    Assert.That(File.ReadAllBytes(this.At("index.html")), Is.EqualTo(first));
  }

  /// <summary>Command lines that cannot be understood are usage errors.</summary>
  [TestCase(new[] { "--check", "--check" }, "option '--check' is given more than once")]
  [TestCase(new[] { "--bogus" }, "unknown option '--bogus'")]
  [TestCase(new[] { "--report" }, "option '--report' requires a value")]
  [TestCase(new[] { "--out", "a", "--out", "b" }, "option '--out' is given more than once")]
  public void ABadCommandLine_IsAUsageError(string[] args, string message)
    => Assert.That(this.Run(args), Is.EqualTo((2, "", $"polypiler-tooling: error PLY0003: {message}{_newLine}")));

  /// <summary>The program dispatches <c>report capability-matrix</c> to the command.</summary>
  [Test]
  public void TheProgram_DispatchesTheReport() {
    var (output, error) = (new StringWriter(), new StringWriter());
    Assert.That(Program.Run(["report", "capability-matrix", "--bogus"], output, error), Is.EqualTo(2));
    Assert.That(error.ToString(), Does.Contain("unknown option '--bogus'"));
  }

  /// <summary>The public entry points refuse null.</summary>
  [Test]
  public void NullArguments_AreRefused() {
    Assert.That(() => CapabilityMatrixCommand.Run(null!, TextWriter.Null, TextWriter.Null, "."), Throws.ArgumentNullException);
    Assert.That(() => CapabilityMatrixCommand.Run([], null!, TextWriter.Null, "."), Throws.ArgumentNullException);
    Assert.That(() => CapabilityMatrixCommand.Run([], TextWriter.Null, null!, "."), Throws.ArgumentNullException);
    Assert.That(() => CapabilityMatrixCommand.Run([], TextWriter.Null, TextWriter.Null, null!), Throws.ArgumentNullException);
  }

}
