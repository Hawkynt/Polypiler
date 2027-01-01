using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Core.Verification.Gates;
using Polypiler.Prototype.Testing;
using Polypiler.Tooling;
using Polypiler.Tooling.Report;
using static Polypiler.Tests.Tooling.Report.DashboardTrees;

namespace Polypiler.Tests.Tooling.Report;

/// <summary>
/// The compatibility dashboard (#637): <c>report dashboard</c> in process over the run trees of
/// <see cref="DashboardTrees"/>, with every expected cell and summary worked out by hand from PRD §23.6
/// (the lowest state among the legs that ran a pair) and written here, not computed by the aggregator.
/// </summary>
[TestFixture]
public sealed class DashboardTests {

  private static readonly string _newLine = Environment.NewLine;

  private string _directory = "";

  [SetUp]
  public void CreateDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-dashboard-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
    File.Copy(DashboardTrees.Capabilities, this.At("capabilities.json"));
  }

  [TearDown]
  public void DeleteDirectory() {
    if (Directory.Exists(this._directory))
      Directory.Delete(this._directory, true);
  }

  private string At(string path) => Path.Combine(this._directory, path);

  private (int ExitCode, string Output, string Error) Run(params string[] args) {
    var (output, error) = (new StringWriter(), new StringWriter());
    var exitCode = DashboardCommand.Run(args, output, error, this._directory);
    return (exitCode, output.ToString(), error.ToString());
  }

  private (int ExitCode, string Output, string Error) Generate(string tree, string commit = Commit, string capabilities = "capabilities.json", string output = "out")
    => this.Run("--runs", tree, "--commit", commit, "--capabilities", capabilities, "--out", output);

  private JsonObject Json(string output = "out") => JsonNode.Parse(File.ReadAllText(this.At(output + "/dashboard.json")))!.AsObject();

  private static JsonObject PairOf(JsonObject dashboard, string from, string to)
    => dashboard["pairs"]!.AsArray().OfType<JsonObject>().Single(pair => (string)pair["from"]! == from && (string)pair["to"]! == to);

  private static string Cell(JsonObject pair, string leg) => (string)pair["cells"]![leg]!["state"]!;

  private void Tree(string name) => DashboardTrees.Write(this._directory, name);

  private string[] Files(string output = "out") => Directory.Exists(this.At(output)) ? Directory.GetFiles(this.At(output), "*", SearchOption.AllDirectories) : [];

  /// <summary>Test design 1 and scenario "A pair verified on every leg is shown as verified".</summary>
  [Test]
  public void AllVerified_IsVerifiedEverywhere() {
    this.Tree("all-verified");
    Assert.That(this.Generate("all-verified"), Is.EqualTo((0, $"wrote out/dashboard.json and out/index.html: 2 pairs on 2 legs at {Commit}{_newLine}", "")));
    var pair = PairOf(this.Json(), "javascript", "csharp");
    Assert.That(((string?)pair["sourceProfile"], (string?)pair["targetProfile"], (string?)pair["summary"]), Is.EqualTo(("node-es2022", "net9", "verified")));
    Assert.That((Cell(pair, "linux-x64"), Cell(pair, "windows-x64")), Is.EqualTo(("verified", "verified")));
    Assert.That((int)pair["cells"]!["linux-x64"]!["fixtures"]!, Is.EqualTo(1));
    Assert.That((string?)pair["cells"]!["windows-x64"]!["runUrl"], Is.EqualTo(RunUrl("windows-x64")));
    var page = CapabilityMatrixPage.Parse(File.ReadAllText(this.At("out/index.html")));
    var row = page.All("tr").Single(tr => tr.Elements().First().Value == "javascript" && tr.Elements().ElementAt(1).Value == "csharp");
    Assert.That(row.Elements().Select(cell => cell.Elements("a").FirstOrDefault()?.Value ?? cell.Value).Skip(4), Is.EqualTo(new[] { "verified", "verified", "verified" }));
  }

  /// <summary>Test design 2: the header and the cells name the toolchain versions as reported.</summary>
  [Test]
  public void ToolchainVersions_AreShown() {
    this.Tree("all-verified");
    this.Generate("all-verified");
    var legs = this.Json()["generatedFrom"]!.AsArray();
    Assert.That(legs.Select(leg => (string?)leg!["leg"]), Is.EqualTo(new[] { "linux-x64", "windows-x64" }));
    Assert.That(legs[0]!["toolchains"]!.ToJsonString(), Is.EqualTo("{\"dotnet-sdk\":\"10.0.404\",\"node\":\"24.11.1\"}"));
    Assert.That(((string?)legs[0]!["runId"], (string?)legs[0]!["finishedAt"]), Is.EqualTo(("100", "2026-12-01T02:00:00Z")));
    var page = CapabilityMatrixPage.Parse(File.ReadAllText(this.At("out/index.html")));
    Assert.That(page.ById("legs")!.Descendants("tr").Skip(1).Select(tr => tr.Elements().Last().Value), Is.All.EqualTo("dotnet-sdk 10.0.404, node 24.11.1"));
    Assert.That(page.All("span").Select(span => span.Value), Has.Some.EqualTo("1 fixture; node 24.11.1"));
  }

  /// <summary>Test design 3: each of the ten gate states as a cell value, shown verbatim.</summary>
  [TestCaseSource(typeof(GateStates), nameof(GateStates.Evidenced))]
  public void EveryState_IsShownVerbatim(GateState state) {
    Leg(this.At("one"), "linux-x64", Commit, (JavaScriptToCSharp, state));
    Assert.That(this.Generate("one").ExitCode, Is.Zero);
    var pair = PairOf(this.Json(), "javascript", "csharp");
    Assert.That((Cell(pair, "linux-x64"), (string?)pair["summary"]), Is.EqualTo((GateStates.Name(state), GateStates.Name(state))));
    Assert.That(File.ReadAllText(this.At("out/index.html")), Does.Contain($">{GateStates.Name(state)}</a>"));
  }

  /// <summary>Test design 4 and the scenarios of the tree <c>mixed</c>: records only, report only, both.</summary>
  [Test]
  public void Mixed_ListsEveryPairOnce() {
    this.Tree("mixed");
    Assert.That(this.Generate("mixed").ExitCode, Is.Zero);
    var dashboard = this.Json();
    var pairs = dashboard["pairs"]!.AsArray().OfType<JsonObject>().Select(pair => ((string)pair["from"]!, (string)pair["to"]!)).ToList();
    Assert.That(pairs, Is.EqualTo(new[] { ("csharp", "rust"), ("javascript", "csharp"), ("kotlin", "perl"), ("powerbasic", "csharp") }));
    Assert.That((string?)PairOf(dashboard, "powerbasic", "csharp")["summary"], Is.EqualTo("compiled"));
    var rust = PairOf(dashboard, "csharp", "rust");
    Assert.That(((string?)rust["summary"], Cell(rust, "linux-x64"), Cell(rust, "windows-x64")), Is.EqualTo(("executed", "executed", "not run")));
    var declared = PairOf(dashboard, "kotlin", "perl");
    Assert.That(((string?)declared["summary"], Cell(declared, "linux-x64"), Cell(declared, "windows-x64")), Is.EqualTo(("planned", "not run", "not run")));
    Assert.That((int)declared["cells"]!["windows-x64"]!["fixtures"]!, Is.Zero);
  }

  /// <summary>Test design 5: the same languages with different target profiles are two rows.</summary>
  [Test]
  public void DifferentProfiles_AreTwoRows() {
    Leg(this.At("two"), "linux-x64", Commit, (JavaScriptToCSharp, GateState.Verified), (new PairKey("javascript", "csharp", "node-es2022", "net8"), GateState.Emitted));
    this.Generate("two");
    var rows = this.Json()["pairs"]!.AsArray().OfType<JsonObject>().Where(pair => (string)pair["from"]! == "javascript").Select(pair => ((string)pair["targetProfile"]!, (string)pair["summary"]!));
    Assert.That(rows, Is.EqualTo(new[] { ("net8", "emitted"), ("net9", "verified") }));
  }

  /// <summary>Test design 6: both colour schemes define every value, each at a contrast of at least 4.5:1.</summary>
  [Test]
  public void BothSchemes_DefineEveryValue() {
    this.Tree("all-verified");
    this.Generate("all-verified");
    var (light, dark) = CapabilityMatrixPage.Parse(File.ReadAllText(this.At("out/index.html"))).Schemes;
    foreach (var value in StatePalette.Values) {
      var css = StatePalette.ClassOf(value);
      Assert.That(CapabilityMatrixPage.Contrast(CapabilityMatrixPage.BodyText(light), CapabilityMatrixPage.Background(light, css)!), Is.GreaterThanOrEqualTo(4.5), value);
      Assert.That(CapabilityMatrixPage.Contrast(CapabilityMatrixPage.BodyText(dark), CapabilityMatrixPage.Background(dark, css)!), Is.GreaterThanOrEqualTo(4.5), value);
    }
  }

  /// <summary>Test design 7: the summary across two legs — equal, adjacent, first against last state.</summary>
  [TestCase(GateState.Verified, GateState.Verified, "verified")]
  [TestCase(GateState.Executed, GateState.Verified, "executed")]
  [TestCase(GateState.Parsed, GateState.PerformanceValidated, "parsed")]
  public void TheSummary_IsTheLowestState(GateState linux, GateState windows, string expected) {
    Leg(this.At("two"), "linux-x64", Commit, (JavaScriptToCSharp, linux));
    Leg(this.At("two"), "windows-x64", Commit, (JavaScriptToCSharp, windows));
    this.Generate("two");
    Assert.That((string?)PairOf(this.Json(), "javascript", "csharp")["summary"], Is.EqualTo(expected));
  }

  /// <summary>Test design 8: with one leg the summary is that leg's cell.</summary>
  [Test]
  public void OneLeg_SummaryIsItsCell() {
    Leg(this.At("one"), "linux-x64", Commit, (JavaScriptToCSharp, GateState.Compiled));
    this.Generate("one");
    var pair = PairOf(this.Json(), "javascript", "csharp");
    Assert.That(((string?)pair["summary"], Cell(pair, "linux-x64")), Is.EqualTo(("compiled", "compiled")));
    Assert.That(pair["cells"]!.AsObject().Count, Is.EqualTo(1));
  }

  /// <summary>Test design 9: a leg with a description but no records runs no declared pair.</summary>
  [Test]
  public void ALegWithoutRecords_RunsNothing() {
    this.Tree("empty");
    Assert.That(this.Generate("empty").ExitCode, Is.Zero);
    Assert.That(this.Json()["pairs"]!.AsArray().Select(pair => Cell(pair!.AsObject(), "linux-x64")), Is.All.EqualTo("not run"));
  }

  /// <summary>A leg whose gate folder is missing holds no records either.</summary>
  [Test]
  public void ALegWithoutAGateFolder_RunsNothing() {
    Directory.CreateDirectory(this.At("bare/linux-x64"));
    File.WriteAllText(this.At("bare/linux-x64/run.json"), Describe("linux-x64", Commit));
    Assert.That(this.Generate("bare").ExitCode, Is.Zero);
  }

  /// <summary>Test design 10: no pair anywhere gives a table with its header only.</summary>
  [Test]
  public void NoPairAnywhere_IsAHeaderOnly() {
    this.Tree("empty");
    File.WriteAllText(this.At("none.json"), "{\n  \"schemaVersion\": 1,\n  \"generatedFrom\": {\n    \"commit\": \"" + Commit + "\",\n    \"gateRecords\": 0\n  },\n  \"states\": [\"planned\", \"parsed\", \"lifted\", \"recognized\", \"proved\", \"legalized\", \"emitted\", \"compiled\", \"executed\", \"verified\", \"performance-validated\"],\n  \"pairs\": []\n}\n");
    Assert.That(this.Generate("empty", capabilities: "none.json"), Is.EqualTo((0, $"wrote out/dashboard.json and out/index.html: 0 pairs on 1 leg at {Commit}{_newLine}", "")));
    var page = CapabilityMatrixPage.Parse(File.ReadAllText(this.At("out/index.html")));
    Assert.That(page.ById("pairs")!.Element("tbody")!.Elements(), Is.Empty);
    Assert.That(page.ById("pairs")!.Element("thead")!.Descendants("th").Select(th => th.Value), Is.EqualTo(new[] { "From", "To", "Source profile", "Target profile", "Summary", "linux-x64" }));
  }

  /// <summary>Test design 12 and scenario "Evidence from another commit is refused".</summary>
  [Test]
  public void AnotherCommit_IsRefused() {
    this.Tree("stale");
    Assert.That(this.Generate("stale"), Is.EqualTo((1, "", $"polypiler-tooling: error PLY0090: dashboard evidence missing or stale: leg 'windows-x64' ran commit {OtherCommit}{_newLine}")));
    Assert.That(this.Files(), Is.Empty);
  }

  /// <summary>Test design 13: a gate record of another commit than its leg's description.</summary>
  [Test]
  public void ARecordOfAnotherCommit_IsRefused() {
    var leg = Leg(this.At("odd"), "linux-x64", OtherCommit, (JavaScriptToCSharp, GateState.Verified));
    File.WriteAllText(Path.Combine(leg, "run.json"), Describe("linux-x64", Commit));
    var (exitCode, _, error) = this.Generate("odd");
    Assert.That((exitCode, error), Is.EqualTo((1, $"polypiler-tooling: error PLY0090: dashboard evidence missing or stale: gate record 'linux-x64/gates/{JavaScriptToCSharp.FileName}' names commit {OtherCommit}, but leg 'linux-x64' ran {Commit}{_newLine}")));
  }

  /// <summary>Test design 14: a leg without its description.</summary>
  [Test]
  public void ALegWithoutRunJson_IsRefused() {
    this.Tree("no-run-json");
    Assert.That(this.Generate("no-run-json"), Is.EqualTo((1, "", $"polypiler-tooling: error PLY0090: dashboard evidence missing or stale: leg 'windows-x64' has no run.json{_newLine}")));
    Assert.That(this.Files(), Is.Empty);
  }

  /// <summary>A description that breaks its schema or is no JSON.</summary>
  [TestCase("{}", "/: Required properties")]
  [TestCase("{", "not JSON: ")]
  public void AnInvalidRunJson_IsRefused(string text, string reason) {
    this.Tree("empty");
    File.WriteAllText(this.At("empty/linux-x64/run.json"), text);
    var (exitCode, _, error) = this.Generate("empty");
    Assert.That(exitCode, Is.EqualTo(1));
    Assert.That(error, Does.StartWith($"polypiler-tooling: error PLY0090: dashboard evidence missing or stale: leg 'linux-x64': run.json {reason}"));
  }

  /// <summary>Two folders whose descriptions name the same leg.</summary>
  [Test]
  public void TwoLegsOfOneName_AreRefused() {
    Leg(this.At("twice"), "linux-x64", Commit);
    Leg(this.At("twice"), "linux-x64b", Commit);
    File.WriteAllText(this.At("twice/linux-x64b/run.json"), Describe("linux-x64", Commit));
    Assert.That(this.Generate("twice").Error, Is.EqualTo($"polypiler-tooling: error PLY0090: dashboard evidence missing or stale: two legs are named 'linux-x64'{_newLine}"));
  }

  /// <summary>Test design 15: a run tree without a leg folder.</summary>
  [Test]
  public void NoLeg_IsRefused() {
    Directory.CreateDirectory(this.At("nothing"));
    Assert.That(this.Generate("nothing"), Is.EqualTo((1, "", $"polypiler-tooling: error PLY0090: dashboard evidence missing or stale: no CI leg found in 'nothing'{_newLine}")));
  }

  /// <summary>Test design 16 and scenario "A gate record whose evidence does not match is not shown".</summary>
  [Test]
  public void TamperedEvidence_IsRefused() {
    this.Tree("tampered");
    var (exitCode, output, error) = this.Generate("tampered");
    Assert.That((exitCode, output), Is.EqualTo((1, "")));
    Assert.That(error, Does.Contain("PLY0058").And.Contain("evidence hash differs"));
    Assert.That(this.Files(), Is.Empty);
  }

  /// <summary>Test design 17: a commit that is not 40 hexadecimal digits, and the other command lines that cannot be understood.</summary>
  [TestCase(new[] { "--runs", "r", "--commit", "abc", "--capabilities", "c", "--out", "o" }, "'--commit' needs 40 lower-case hexadecimal digits, not 'abc'")]
  [TestCase(new[] { "--bogus" }, "unknown option '--bogus'")]
  [TestCase(new[] { "--runs" }, "option '--runs' requires a value")]
  [TestCase(new[] { "--runs", "a", "--runs", "b" }, "option '--runs' is given more than once")]
  [TestCase(new[] { "--runs", "a" }, "option '--commit' is required")]
  public void ABadCommandLine_IsAUsageError(string[] args, string message)
    => Assert.That(this.Run(args), Is.EqualTo((2, "", $"polypiler-tooling: error PLY0003: {message}{_newLine}")));

  /// <summary>Test design 18: a missing capability report or run tree.</summary>
  [Test]
  public void MissingInputs_ArePly0004() {
    this.Tree("all-verified");
    Assert.That(this.Generate("all-verified", capabilities: "absent.json").Error, Is.EqualTo($"polypiler-tooling: error PLY0004: 'absent.json' cannot be read: the capability report does not exist{_newLine}"));
    Assert.That(this.Generate("absent").Error, Is.EqualTo($"polypiler-tooling: error PLY0004: 'absent' cannot be read: the run tree does not exist{_newLine}"));
  }

  /// <summary>A capability report the loader refuses.</summary>
  [Test]
  public void AnInvalidCapabilityReport_IsRefused() {
    this.Tree("all-verified");
    File.WriteAllText(this.At("bad.json"), "{}");
    var (exitCode, _, error) = this.Generate("all-verified", capabilities: "bad.json");
    Assert.That(exitCode, Is.EqualTo(1));
    Assert.That(error, Does.StartWith("polypiler-tooling: error PLY0040: bad.json: "));
  }

  /// <summary>An output directory that cannot be created.</summary>
  [Test]
  public void AnUnwritableOutput_IsPly0005() {
    this.Tree("all-verified");
    File.WriteAllText(this.At("file"), "");
    var (exitCode, _, error) = this.Generate("all-verified", output: "file/out");
    Assert.That(exitCode, Is.EqualTo(1));
    Assert.That(error, Does.StartWith("polypiler-tooling: error PLY0005: the output directory 'file/out' cannot be written: "));
  }

  /// <summary>Test design 19: a profile that needs escaping is escaped and the page stays well-formed.</summary>
  [Test]
  public void Markup_IsEscaped() {
    this.Tree("empty");
    File.WriteAllText(this.At("odd.json"), File.ReadAllText(DashboardTrees.Capabilities).Replace("\"sourceProfile\": \"jvm17\"", "\"sourceProfile\": \"a<b&c\"", StringComparison.Ordinal));
    Assert.That(this.Generate("empty", capabilities: "odd.json").ExitCode, Is.Zero);
    var text = File.ReadAllText(this.At("out/index.html"));
    Assert.That(text, Does.Contain("<td>a&lt;b&amp;c</td>").And.Contain("a\\u003cb\\u0026c"));
    var page = CapabilityMatrixPage.Parse(text);
    Assert.That(JsonNode.Parse(page.ById(DashboardHtml.DataId)!.Value)!.ToJsonString(), Is.EqualTo(JsonNode.Parse(File.ReadAllText(this.At("out/dashboard.json")))!.ToJsonString()));
  }

  /// <summary>
  /// Measurements: every cell that is not "not run" resolves to a record of the named commit, no
  /// declared pair is missing, two runs give identical bytes, and the page loads nothing.
  /// </summary>
  [TestCase("all-verified")]
  [TestCase("mixed")]
  [TestCase("empty")]
  public void TheMeasurements_Hold(string name) {
    this.Tree(name);
    Assert.That(this.Generate(name).ExitCode, Is.Zero);
    Assert.That(this.Generate(name, output: "again").ExitCode, Is.Zero);
    foreach (var file in new[] { "dashboard.json", "index.html" })
      Assert.That(File.ReadAllBytes(this.At("again/" + file)), Is.EqualTo(File.ReadAllBytes(this.At("out/" + file))), file);

    var dashboard = this.Json();
    var schema = JsonSchema.FromText(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "schemas", "dashboard.schema.json")), new BuildOptions { SchemaRegistry = new SchemaRegistry() });
    Assert.That(schema.Evaluate(JsonDocument.Parse(File.ReadAllText(this.At("out/dashboard.json"))).RootElement).IsValid, Is.True, "dashboard.json breaks its schema");
    var description = JsonSchema.FromText(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "schemas", "run-description.schema.json")), new BuildOptions { SchemaRegistry = new SchemaRegistry() });
    foreach (var leg in Directory.GetDirectories(this.At(name)))
      Assert.That(description.Evaluate(JsonDocument.Parse(File.ReadAllText(Path.Combine(leg, "run.json"))).RootElement).IsValid, Is.True, leg);
    foreach (var pair in dashboard["pairs"]!.AsArray().OfType<JsonObject>())
      foreach (var (leg, cell) in pair["cells"]!.AsObject()) {
        if ((string)cell!["state"]! == "not run")
          continue;
        var key = new PairKey((string)pair["from"]!, (string)pair["to"]!, (string)pair["sourceProfile"]!, (string)pair["targetProfile"]!);
        var record = JsonNode.Parse(File.ReadAllText(Path.Combine(this.At(name), leg, "gates", key.FileName)))!;
        Assert.That((string?)record["commit"], Is.EqualTo(Commit));
      }

    var declared = CapabilityReport.Load(File.OpenRead(DashboardTrees.Capabilities)).Pairs.Select(pair => (pair.From, pair.To, pair.SourceProfile, pair.TargetProfile));
    var listed = dashboard["pairs"]!.AsArray().OfType<JsonObject>().Select(pair => ((string)pair["from"]!, (string)pair["to"]!, (string)pair["sourceProfile"]!, (string)pair["targetProfile"]!));
    Assert.That(declared.Except(listed), Is.Empty);

    var page = CapabilityMatrixPage.Parse(File.ReadAllText(this.At("out/index.html")));
    Assert.That(page.All("script").Select(script => (string?)script.Attribute("type")), Is.All.EqualTo("application/json"));
    Assert.That(page.Text, Does.Not.Contain("src="));
    var references = page.All("a").Select(link => (string)link.Attribute("href")!).ToList();
    Assert.That(references.Distinct(), Is.SubsetOf(new[] { RunUrl("linux-x64"), RunUrl("windows-x64") }));
    Assert.That(page.Text.Split("href=").Length - 1, Is.EqualTo(references.Count));
    Assert.That(page.Text.Split("http").Length - 1, Is.EqualTo(references.Count + page.Text.Split("\"runUrl\"").Length - 1));
  }

  /// <summary>The program dispatches <c>report dashboard</c> to the command.</summary>
  [Test]
  public void TheProgram_DispatchesTheReport() {
    var (output, error) = (new StringWriter(), new StringWriter());
    Assert.That(Program.Run(["report", "dashboard", "--bogus"], output, error), Is.EqualTo(2));
    Assert.That(error.ToString(), Does.Contain("unknown option '--bogus'"));
  }

  /// <summary>The public entry points refuse null.</summary>
  [Test]
  public void NullArguments_AreRefused() {
    Assert.That(() => DashboardCommand.Run(null!, TextWriter.Null, TextWriter.Null, "."), Throws.ArgumentNullException);
    Assert.That(() => DashboardCommand.Run([], null!, TextWriter.Null, "."), Throws.ArgumentNullException);
    Assert.That(() => DashboardCommand.Run([], TextWriter.Null, null!, "."), Throws.ArgumentNullException);
    Assert.That(() => DashboardCommand.Run([], TextWriter.Null, TextWriter.Null, null!), Throws.ArgumentNullException);
    Assert.That(() => DashboardHtml.Render(null!), Throws.ArgumentNullException);
    Assert.That(() => RunDescription.Parse(null!, out _), Throws.ArgumentNullException);
    var report = CapabilityReport.Load(File.OpenRead(DashboardTrees.Capabilities));
    var sink = new DiagnosticBag();
    Assert.That(() => DashboardAggregator.Aggregate(null!, "", Commit, report, sink), Throws.ArgumentNullException);
    Assert.That(() => DashboardAggregator.Aggregate(".", null!, Commit, report, sink), Throws.ArgumentNullException);
    Assert.That(() => DashboardAggregator.Aggregate(".", "", null!, report, sink), Throws.ArgumentNullException);
    Assert.That(() => DashboardAggregator.Aggregate(".", "", Commit, null!, sink), Throws.ArgumentNullException);
    Assert.That(() => DashboardAggregator.Aggregate(".", "", Commit, report, null!), Throws.ArgumentNullException);
  }

  /// <summary>Adds a corpus run of csharp to go to a leg of a tree: one entry that passes, one that was refused.</summary>
  private static void Corpus(string leg, string commit) {
    DashboardTrees.CopyEvidence(Path.Combine(leg, "corpus", "evidence"));
    var recorder = new GateRecorder(Path.Combine(leg, "corpus", "gates"), commit);
    recorder.RecordRun(_corpusPair,
      [new("e", [.. GateStates.Evidenced.Where(state => state <= GateState.Verified && !GateStates.IsOptional(state)).Select(state => recorder.Evidence(state, Path.Combine(recorder.Root, DashboardTrees.EvidenceOf(state))))])],
      [new("r", "a reason")]);
  }

  private static readonly PairKey _corpusPair = new("csharp", "go", "net10.0", "go1.27");

  /// <summary>The corpus run of a leg (#4575) is a column of its own: it neither hides nor changes the leg's fixtures.</summary>
  [Test]
  public void ACorpusRun_IsAColumnOfItsOwn_WithItsCounts() {
    this.Tree("all-verified");
    Corpus(this.At("all-verified/linux-x64"), Commit);
    var (exitCode, output, error) = this.Generate("all-verified");
    Assert.That((exitCode, error), Is.EqualTo((0, "")));
    Assert.That(output, Does.Contain("3 pairs on 3 legs"));
    var pair = PairOf(this.Json(), "csharp", "go");
    Assert.That(((string)pair["summary"]!, Cell(pair, "linux-x64"), Cell(pair, "linux-x64-corpus")), Is.EqualTo(("verified", "not run", "verified")));
    Assert.That(pair["cells"]!["linux-x64-corpus"]!["corpus"]!.ToJsonString(), Is.EqualTo("""{"entries":2,"passed":1,"refused":1}"""));
    Assert.That(PairOf(this.Json(), "javascript", "csharp")["cells"]!["linux-x64"]!["corpus"], Is.Null);
    Assert.That(File.ReadAllText(this.At("out/index.html")), Does.Contain("1 of 2 entries pass, 1 refused"));
    var schema = JsonSchema.FromText(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "schemas", "dashboard.schema.json")), new BuildOptions { SchemaRegistry = new SchemaRegistry() });
    Assert.That(schema.Evaluate(JsonDocument.Parse(File.ReadAllText(this.At("out/dashboard.json"))).RootElement).IsValid, Is.True);
  }

  [Test]
  public void ACorpusRunOfAnotherCommit_IsRefused() {
    this.Tree("all-verified");
    Corpus(this.At("all-verified/linux-x64"), OtherCommit);
    var (exitCode, _, error) = this.Generate("all-verified");
    Assert.That(exitCode, Is.EqualTo(1));
    Assert.That(error, Does.Contain($"PLY0090: dashboard evidence missing or stale: gate record 'linux-x64/corpus/gates/{_corpusPair.FileName}' names commit {OtherCommit}"));
    Assert.That(this.Files(), Is.Empty);
  }

}
