using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Corpus;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Tooling.Corpus;

/// <summary>
/// Whole folders in the C# corpus (#4572), with a runner that stands in for polypiler and the toolchains:
/// what the list takes, what is given to <c>translate</c>, the inputs, the recorded states and the report;
/// and the JavaScript driver. The real toolchains run in <c>infra-corpus-csharp-folders.feature</c>.
/// </summary>
[TestFixture]
public sealed class CSharpCorpusFolderTests {

  private const string Folder = "mini.folder";

  private string _root = "";

  [SetUp]
  public void CreateRoot() {
    this._root = Scratch.Create("polypiler-corpus-folder-");
    CSharpMiniCorpus.Create(this._root);
  }

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  /// <summary>Answers every case with two bytes, <c>!</c> where <paramref name="wrong"/> says so of the folder of the program.</summary>
  private sealed class FakeRunner(ProcessResult translation, Func<string, bool>? wrong = null) : IProcessRunner {

    public List<IReadOnlyList<string>> Translations { get; } = [];

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      if (argv.Contains("translate")) {
        this.Translations.Add(argv);
        return translation;
      }

      var folder = Path.GetDirectoryName(argv.First(argument => argument.EndsWith("Driver.csproj", StringComparison.Ordinal) || argument.EndsWith("driver.mjs", StringComparison.Ordinal)))!;
      var answer = wrong?.Invoke(Path.GetFileName(folder)) == true ? "! no" : "0307";
      File.WriteAllLines(Path.Combine(folder, CSharpCorpusDriver.Results), File.ReadLines(Path.Combine(folder, CSharpCorpusDriver.Cases)).Select(_ => answer));
      return new(0, "", "", false);
    }

  }

  private static ProcessResult Fine => new(0, "", "", false);

  private static ProcessResult Refusal => new(3, "", "a: error PLY1002: no", false);

  private (int ExitCode, string Output, string Error) Run(IProcessRunner runner, params string[] args) {
    using var output = new StringWriter { NewLine = "\n" };
    using var error = new StringWriter { NewLine = "\n" };
    var exitCode = new CSharpCorpusCommand(runner, this._root).Run(args, output, error);
    return (exitCode, output.ToString(), error.ToString());
  }

  private static void Refused(Action action, string reason) {
    var exception = Assert.Throws<CorpusException>(() => action());
    Assert.That((exception!.Diagnostics.Single().Code, exception.Message), Is.EqualTo((CorpusDiagnostics.ManifestInvalid, exception.Message)));
    Assert.That(exception.Message, Does.Contain(reason));
  }

  // --- the list --------------------------------------------------------------------------------------

  private const string Methods = "methods: [{name: M, vectors: []}]";

  [TestCase("entries: [{id: a, fixture: f, type: T, " + Methods + ", states: {}}]", "entry 'a' has states, which only a folder has")]
  [TestCase("entries: []\nfolders: [{id: a, fixture: f, type: T, adapter: x, " + Methods + "}]", "folder 'a' needs 'states' and an 'adapter', and no 'uses'")]
  [TestCase("entries: []\nfolders: [{id: a, fixture: f, type: T, states: {}, " + Methods + "}]", "folder 'a' needs 'states' and an 'adapter', and no 'uses'")]
  [TestCase("entries: []\nfolders: [{id: a, fixture: f, type: T, adapter: x, uses: [U], states: {}, " + Methods + "}]", "folder 'a' needs 'states' and an 'adapter', and no 'uses'")]
  [TestCase("entries: []\nfolders: [{id: a, fixture: f, type: T, adapter: x, states: {go: fine}, " + Methods + "}]", "folder 'a' has the state 'fine' of 'go'")]
  [TestCase("entries: []\nfolders: [{id: a, fixture: f, type: T, adapter: x, states: {cobol: passes}, " + Methods + "}]", "folder 'a' has the state 'passes' of 'cobol'")]
  [TestCase("entries: []\nfolders: [{id: a, fixture: f, type: T, adapter: x, states: {}, methods: []}]", "entry 'a' names no method")]
  [TestCase("entries: [{id: a, fixture: f, type: T, " + Methods + "}]\nfolders: [{id: a, fixture: f, type: T, adapter: x, states: {}, " + Methods + "}]", "entry 'a' is declared twice")]
  public void List_WithAFolderThatIsNone_IsRefused(string text, string reason) => Refused(() => CSharpCorpusList.Parse("schema: 1\n" + text), reason);

  [Test]
  public void List_TakesEveryState_AndAListWithoutFolders() {
    var folder = CSharpCorpusList.Parse("schema: 1\nentries: []\nfolders: [{id: a, fixture: f, type: T, adapter: x, states: {go: passes, rust: refused, javascript: differs}, " + Methods + "}]").Folders!.Single();
    Assert.That((folder.IsFolder, folder.States!["go"], folder.States["rust"], folder.States["javascript"]), Is.EqualTo((true, "passes", "refused", "differs")));
    Assert.That(CSharpCorpusList.Parse("schema: 1\nentries: []").Folders, Is.Null);
  }

  [Test]
  public void List_OfTheRepository_RecordsWhatEveryFolderReached() {
    var root = PrototypeFixture.RepositoryRoot;
    var corpus = CorpusManifest.Load(Path.Combine(root, CorpusManifest.RepositoryPath));
    var folders = CSharpCorpusList.Load(root).Folders!;
    Assert.That(folders.Select(folder => folder.Id), Is.EqualTo(new[] { "folder.lz4", "folder.snappy", "folder.lzrle", "folder.lzss" }));
    Assert.That(folders.Select(folder => corpus.Fixture(folder.Fixture)), Has.None.Null);
    Assert.That(folders.Select(folder => folder.States!.Keys.Order()), Has.All.EqualTo(CSharpCorpusCommand.Targets.Order()));
  }

  // --- the harness -------------------------------------------------------------------------------------

  /// <summary>Every file of the folder is translated as it is, with the adapter in front, as one folder and with the implicit usings.</summary>
  [Test]
  public void Folder_IsTranslatedWhole() {
    var runner = new FakeRunner(Fine);
    Assert.That(this.Run(runner, Folder, "--targets", "javascript").ExitCode, Is.Zero);
    var input = Path.GetFullPath(Path.Combine(this._root, CSharpCorpusCommand.Work, Folder, "input"));
    var argv = runner.Translations.Single();
    Assert.That(argv.Skip(argv.ToList().IndexOf("translate") + 1).Take(5), Is.EqualTo(new[] { input, "--from", "csharp", "--to", "javascript" }));
    Assert.That(argv, Does.Contain("--implicit-usings"));
    Assert.That(Scratch.Files(input), Is.EqualTo(new[] { "Adapter/MiniFolder.cs", "src/folder/ICodec.cs", "src/folder/RunCodec.cs", "src/folder/RunLimits.cs" }));
    var original = Path.Combine(PrototypeFixture.RepositoryRoot, CSharpMiniCorpus.Fixture, "folder", "RunCodec.cs");
    Assert.That(File.ReadAllText(Path.Combine(input, "src", "folder", "RunCodec.cs")), Is.EqualTo(File.ReadAllText(original)));
  }

  /// <summary>A class entry is still cut out of its file and has no implicit usings.</summary>
  [Test]
  public void Class_IsNotTranslatedAsAFolder() {
    var runner = new FakeRunner(Fine);
    this.Run(runner, "mini.refused", "--targets", "javascript");
    Assert.That(runner.Translations.Single(), Does.Contain(Path.GetFullPath(Path.Combine(this._root, CSharpCorpusCommand.Work, "mini.refused", "Refused.cs"))).And.Not.Contain("--implicit-usings"));
  }

  [Test]
  public void FolderThatIsNotImported_IsRefused() {
    foreach (var file in Directory.EnumerateFiles(this._root, "*.cs", SearchOption.AllDirectories).ToList())
      File.Delete(file);
    Assert.That(this.Run(new FakeRunner(Fine), Folder).Error, Does.Contain("is not imported; run 'polypiler-tooling corpus import --fixture mini.folder'"));
    Scratch.Delete(Path.Combine(this._root, "corpus"));
    Assert.That(this.Run(new FakeRunner(Fine), Folder).Error, Does.Contain("is not imported"));
  }

  // --- the inputs -----------------------------------------------------------------------------------------

  /// <summary>Test design 2: 0, 1, 65535 and 65536 bytes; and text.</summary>
  [Test]
  public void Spans_OfAFolder_HaveTheLimitsAndText_AndAreTheSameOnEveryRun() {
    var spans = CSharpCorpusCases.Spans(true);
    Assert.That(new[] { 0, 1, 65535, 65536 }, Is.SubsetOf(spans.Select(span => span == "-" ? 0 : span.Length / 2)));
    Assert.That(spans.Take(CSharpCorpusCases.Spans().Count), Is.EqualTo(CSharpCorpusCases.Spans()));
    var texts = spans.Where(span => span != "-").Select(Convert.FromHexString).Where(data => data.Length > 1 && data.All(value => value is (byte)'\n' or >= 32 and < 127)).ToList();
    Assert.That(texts.Select(text => text.Length), Is.SupersetOf(new[] { 5, 80, 1000, 65535, 65536 }));
    Assert.That(CSharpCorpusCases.Spans(true), Is.EqualTo(spans));
  }

  /// <summary>Test design 4: a stream is also cut in half and changed in the middle, for a folder alone.</summary>
  [TestCase(true, 8)]
  [TestCase(false, 6)]
  public void DamagedStreams_OfAFolder_AreCutAndChangedInTheMiddle(bool folder, int count) {
    var entry = new CSharpCorpusEntry("e", "f", "T", [new("D", [], true, "T.E")], States: folder ? new Dictionary<string, string>() : null);
    var streams = new Dictionary<string, IReadOnlyList<CSharpCorpusStream>> { ["D"] = [new("01020304", 3)] };
    var cases = CSharpCorpusCases.Of(entry, [new("D", [CSharpCorpusSource.Span, "int"], CSharpCorpusSource.Bytes)], streams).Select(checking => checking.Line).ToList();
    Assert.That(cases, Has.Count.EqualTo(count));
    Assert.That(cases.Contains("D 0102 3") && cases.Contains("D 01025604 3"), Is.EqualTo(folder));
  }

  // --- the recorded states ---------------------------------------------------------------------------------

  /// <summary>The mini folder is recorded as passing on C# and as refused on Rust.</summary>
  [Test]
  public void FolderThatPassed_AndIsRefusedOrDiffers_FailsTheRun() {
    var refused = this.Run(new FakeRunner(Refusal), Folder, "--targets", "csharp");
    Assert.That((refused.ExitCode, refused.Error), Is.EqualTo((1, "polypiler-tooling: mini.folder on csharp is recorded as 'passes' in tooling/corpus/csharp.yaml and is 'refused'\n")));
    var different = this.Run(new FakeRunner(Fine, folder => folder == "csharp"), Folder, "--targets", "csharp");
    Assert.That((different.ExitCode, different.Error), Is.EqualTo((1, "polypiler-tooling: mini.folder on csharp is recorded as 'passes' in tooling/corpus/csharp.yaml and is 'differs'\n")));
  }

  [Test]
  public void FolderThatIsAsRecorded_OrBetter_OrHasNoRecord_DoesNotFailTheRun() {
    var same = this.Run(new FakeRunner(Fine), Folder, "--targets", "csharp,javascript");
    Assert.That((same.ExitCode, same.Error), Is.EqualTo((0, "")));
    Assert.That(same.Output, Does.Not.Contain("recorded"));
    var list = Path.Combine(this._root, CSharpCorpusList.RepositoryPath);
    File.WriteAllText(list, File.ReadAllText(list).Replace("csharp: passes", "csharp: refused", StringComparison.Ordinal));
    var better = this.Run(new FakeRunner(Fine), Folder, "--targets", "csharp");
    Assert.That((better.ExitCode, better.Error), Is.EqualTo((0, "")));
    Assert.That(better.Output, Does.EndWith("polypiler-tooling: mini.folder on csharp is recorded as 'refused' in tooling/corpus/csharp.yaml and is 'passes'\n"));
  }

  // --- the command and the report ----------------------------------------------------------------------------

  [Test]
  public void Folders_AreTakenByTheirOption_WithJavaScript() {
    var runner = new FakeRunner(Refusal);
    var run = this.Run(runner, "--folders");
    Assert.That(run.Output, Does.StartWith("mini.folder: "));
    Assert.That(runner.Translations.Select(argv => argv[argv.ToList().IndexOf("--to") + 1]), Is.EqualTo(CSharpCorpusCommand.Targets).And.Contain("javascript"));
  }

  [Test]
  public void FoldersOfAListWithoutOne_AreReported() {
    var list = Path.Combine(this._root, CSharpCorpusList.RepositoryPath);
    File.WriteAllText(list, "schema: 1\nentries: []\n");
    Assert.That(this.Run(new FakeRunner(Fine), "--folders").Error, Does.Contain("PLY0026").And.Contain("there is no folder"));
    Assert.That(this.Run(new FakeRunner(Fine), "mini.gone").Error, Does.Contain("there is no entry 'mini.gone'"));
    File.AppendAllText(list, "folders: []\n");
    Assert.That(this.Run(new FakeRunner(Fine), "--folders").Error, Does.Contain("there is no folder"));
  }

  /// <summary>The folders and the classes each replace their own part of a report and keep the other.</summary>
  [Test]
  public void Report_KeepsThePartTheRunIsNotAbout() {
    var report = Path.Combine(this._root, "report.md");
    string Written(params string[] args) {
      Assert.That(this.Run(new FakeRunner(Fine), [.. args, "--report", report]).ExitCode, Is.Zero);
      return File.ReadAllText(report);
    }

    var alone = Written("--folders", "--targets", "csharp");
    Assert.That(alone, Does.StartWith("## Whole folders\n").And.Contain("corpus csharp --folders --targets csharp --report").And.Match(@"\| `mini\.folder` \| `Encode`, `Decode` \| 1 / (\d+) \| \1 / \1 pass \|\n$"));
    Assert.That(Written("--folders", "--targets", "csharp"), Is.EqualTo(alone));
    File.WriteAllText(report, "# T\n\nOld text.\n\n" + alone);
    Assert.That(Written("--folders", "--targets", "csharp"), Is.EqualTo("# T\n\nOld text.\n\n" + alone));
  }

  [TestCase("", "", "")]
  [TestCase("# A\n\ntext\n", "# A\n\ntext", "")]
  [TestCase("## Whole folders\n\nb\n", "", "## Whole folders\n\nb")]
  [TestCase("# A\r\n\r\n## Whole folders\r\n\r\nb\r\n", "# A", "## Whole folders\n\nb")]
  [TestCase("# A\n\n### Whole folders\n", "# A\n\n### Whole folders", "")]
  public void Split_FindsThePartAboutFolders(string report, string classes, string folders) {
    Assert.That(CSharpCorpusReport.Split(report), Is.EqualTo((classes, folders)));
    Assert.That(CSharpCorpusReport.Join(classes, folders), Is.EqualTo(report.Length == 0 ? "\n" : report.ReplaceLineEndings("\n")));
  }

  // --- the JavaScript driver ----------------------------------------------------------------------------------

  private static CSharpCorpusSource Source(params CSharpCorpusSignature[] methods) => new("", "A", methods, "");

  [Test]
  public void JavaScript_CallsWithTheTypeOfEveryParameter() {
    var program = CSharpCorpusDriver.JavaScript(Source(new("M", [CSharpCorpusSource.Span, "byte", "int", "ulong", "long"], "int"), new("B", [], CSharpCorpusSource.Bytes)));
    Assert.That(program, Does.Contain("  \"M\": part => String(translation.M(bytes(part[1]), Number(part[2]), Number(part[3]), BigInt(part[4]), BigInt(part[5]))),\n  \"B\": part => hexadecimal(translation.B()),\n"));
    Assert.That(program, Does.Contain("from \"./src/A.mjs\""));
  }

  [Test]
  public void JavaScript_IsRunByNode() {
    var folder = Path.Combine(this._root, "program");
    Assert.That(CSharpCorpusDriver.Write(folder, "javascript", Source()), Is.EqualTo(new[] { "node", Path.Combine(folder, "driver.mjs"), Path.Combine(folder, CSharpCorpusDriver.Cases), Path.Combine(folder, CSharpCorpusDriver.Results) }));
    Assert.That(File.Exists(Path.Combine(folder, "driver.mjs")), Is.True);
  }

  [TestCase("file:///x/driver.mjs:2\nimport x\n^^^\n\nSyntaxError: The requested module has no export\n    at y", "SyntaxError: The requested module has no export")]
  [TestCase("Error [ERR_MODULE_NOT_FOUND]: Cannot find module", "Error [ERR_MODULE_NOT_FOUND]: Cannot find module")]
  [TestCase("killed", "killed")]
  public void JavaScript_FirstErrorIsThatOfNode(string text, string error) => Assert.That(CSharpCorpusDriver.FirstError("javascript", text), Is.EqualTo(error));

}
