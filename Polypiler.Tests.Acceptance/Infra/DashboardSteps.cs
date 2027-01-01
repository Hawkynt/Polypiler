using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Core.Verification.Gates;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Tooling.Report;
using Polypiler.Tooling.Report;
using Reqnroll;
using static Polypiler.Tests.Tooling.Report.DashboardTrees;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/infra-dashboard.feature</c> (#637). A run tree of
/// <see cref="DashboardTrees"/> is written into the scenario's workspace with the real
/// <see cref="GateRecorder"/>, beside the committed capability report as <c>capabilities.json</c>; the
/// command lines run the real <c>polypiler-tooling</c> there, and "the dashboard is generated" runs the
/// same command in process, logging its result as a command line's. The expected states are the
/// scenarios' own, worked out by hand.
/// </summary>
[Binding, Scope(Feature = "Compatibility dashboard built from CI results")]
public sealed class DashboardSteps(ScenarioWorkspace workspace, CommandLog log) {

  private string _tree = "";
  private PairKey? _pair;

  /// <summary>Writes a tree and checks its legs and commit.</summary>
  [Given("^the run tree " + StepText.Quoted + " with legs " + StepText.Quoted + " and " + StepText.Quoted + " at commit " + StepText.Quoted + "$")]
  public void TreeWithLegs(string name, string first, string second, string commit) {
    this.Write(name);
    Assert.That(Directory.GetDirectories(workspace.Resolve(name)).Select(Path.GetFileName).Order(StringComparer.Ordinal), Is.EqualTo(new[] { first, second }));
    foreach (var leg in new[] { first, second })
      Assert.That(RunDescription.Parse(File.ReadAllText(workspace.Resolve($"{name}/{leg}/run.json")), out _)!.Commit, Is.EqualTo(commit));
  }

  /// <summary>Checks that both legs hold a record of a pair at a state.</summary>
  [Given("^both legs hold a gate record with state " + StepText.Quoted + " for the pair ([a-z]+) to ([a-z]+), profiles " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void BothLegsHold(string state, string from, string to, string sourceProfile, string targetProfile) {
    this._pair = new(from, to, sourceProfile, targetProfile);
    foreach (var leg in Directory.GetDirectories(workspace.Resolve(this._tree)))
      Assert.That(GateStates.Name(Store(leg).StateOf(this._pair)), Is.EqualTo(state));
  }

  /// <summary>Writes the tree <c>mixed</c> and checks a pair on its two legs.</summary>
  [Given("^the run tree " + StepText.Quoted + " where the pair ([a-z]+) to ([a-z]+) is " + StepText.Quoted + " on " + StepText.Quoted + " and " + StepText.Quoted + " on " + StepText.Quoted + "$")]
  public void TreeWherePair(string name, string from, string to, string firstState, string firstLeg, string secondState, string secondLeg) {
    this.Write(name);
    Assert.That(this.StateOn(firstLeg, from, to), Is.EqualTo(firstState));
    Assert.That(this.StateOn(secondLeg, from, to), Is.EqualTo(secondState));
  }

  /// <summary>Checks that a pair has a record on one leg only.</summary>
  [Given("^the pair ([a-z]+) to ([a-z]+) has a record with state " + StepText.Quoted + " on " + StepText.Quoted + " only$")]
  public void PairOnOneLeg(string from, string to, string state, string leg) {
    Assert.That(this.StateOn(leg, from, to), Is.EqualTo(state));
    foreach (var other in Directory.GetDirectories(workspace.Resolve(this._tree)).Select(Path.GetFileName).Where(other => other != leg))
      Assert.That(this.StateOn(other!, from, to), Is.Null);
  }

  /// <summary>Writes a tree and checks that the capability report declares a pair.</summary>
  [Given("^the run tree " + StepText.Quoted + " and a capability report declaring the pair ([a-z]+) to ([a-z]+)$")]
  public void TreeAndDeclared(string name, string from, string to) {
    this.Write(name);
    Assert.That(CapabilityReport.Load(File.OpenRead(workspace.Resolve("capabilities.json"))).Pairs.Where(pair => pair.From == from && pair.To == to), Is.Not.Empty);
  }

  /// <summary>Writes the tree <c>stale</c> and checks the commit one leg names.</summary>
  [Given("^the run tree " + StepText.Quoted + " whose " + StepText.Quoted + " run.json names commit " + StepText.Quoted + "$")]
  public void TreeWhoseLegNames(string name, string leg, string commit) {
    this.Write(name);
    Assert.That(RunDescription.Parse(File.ReadAllText(workspace.Resolve($"{name}/{leg}/run.json")), out _)!.Commit, Is.EqualTo(commit));
  }

  /// <summary>Writes the tree <c>tampered</c>.</summary>
  [Given("^the run tree " + StepText.Quoted + " where one evidence file was altered after its hash was recorded$")]
  public void TreeTampered(string name) => this.Write(name);

  /// <summary>Writes a tree.</summary>
  [Given("^the run tree " + StepText.Quoted + "$")]
  public void Tree(string name) => this.Write(name);

  /// <summary>Generates the dashboard of the tree's commit into <c>out</c>, in process.</summary>
  [When("^the dashboard is generated for the tree's commit$")]
  public void Generated() => this.Generate("out");

  /// <summary>Generates the dashboard into <c>out</c> and <c>later</c>; the command reads no clock, so the hour between the runs cannot show.</summary>
  [When("^the dashboard is generated twice, one hour apart$")]
  public void GeneratedTwice() {
    this.Generate("out");
    this.Generate("later");
  }

  /// <summary>Checks the summary and the cells of the pair of the scenario.</summary>
  [Then("^" + StepText.Quoted + " lists that pair with summary " + StepText.Quoted + " and cells " + StepText.Quoted + ": " + StepText.Quoted + ", " + StepText.Quoted + ": " + StepText.Quoted + "$")]
  public void ListsThatPair(string file, string summary, string firstLeg, string firstState, string secondLeg, string secondState) {
    var pair = Pair(JsonNode.Parse(File.ReadAllText(workspace.Resolve(file)))!.AsObject(), this._pair!.From, this._pair.To);
    Assert.That((string?)pair["sourceProfile"], Is.EqualTo(this._pair.SourceProfile));
    Assert.That((string?)pair["targetProfile"], Is.EqualTo(this._pair.TargetProfile));
    Assert.That((string?)pair["summary"], Is.EqualTo(summary));
    Assert.That(((string?)pair["cells"]![firstLeg]!["state"], (string?)pair["cells"]![secondLeg]!["state"]), Is.EqualTo((firstState, secondState)));
  }

  /// <summary>Parses the page as XML and finds a row with three texts.</summary>
  [Then("^" + StepText.Quoted + " is well-formed and contains a row with the text " + StepText.Quoted + ", " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void PageRow(string file, string first, string second, string third) {
    var page = CapabilityMatrixPage.Parse(File.ReadAllText(workspace.Resolve(file)));
    Assert.That(page.All("tr").Select(row => row.Elements().Select(cell => cell.Elements("a").FirstOrDefault()?.Value ?? cell.Value).ToList()),
      Has.Some.Matches<System.Collections.Generic.List<string>>(cells => cells.Contains(first) && cells.Contains(second) && cells.Contains(third)));
  }

  /// <summary>Checks the summary of a pair.</summary>
  [Then("^the pair ([a-z]+) to ([a-z]+) has summary " + StepText.Quoted + "$")]
  public void PairSummary(string from, string to, string summary) => Assert.That((string?)Pair(this.Dashboard(), from, to)["summary"], Is.EqualTo(summary));

  /// <summary>Checks the summary of a pair and one of its cells.</summary>
  [Then("^the pair ([a-z]+) to ([a-z]+) has summary " + StepText.Quoted + " and cell " + StepText.Quoted + ": " + StepText.Quoted + "$")]
  public void PairSummaryAndCell(string from, string to, string summary, string leg, string state) {
    var pair = Pair(this.Dashboard(), from, to);
    Assert.That(((string?)pair["summary"], (string?)pair["cells"]![leg]!["state"]), Is.EqualTo((summary, state)));
  }

  /// <summary>Checks a pair listed with a summary and both cells at one value.</summary>
  [Then("^the pair ([a-z]+) to ([a-z]+) is listed with summary " + StepText.Quoted + " and both cells " + StepText.Quoted + "$")]
  public void PairListed(string from, string to, string summary, string state) {
    var pair = Pair(this.Dashboard(), from, to);
    Assert.That((string?)pair["summary"], Is.EqualTo(summary));
    Assert.That(pair["cells"]!.AsObject().Select(cell => (string?)cell.Value!["state"]), Is.EqualTo(new[] { state, state }));
  }

  /// <summary>Checks that a directory holds no file, or does not exist.</summary>
  [Then("^the directory " + StepText.Quoted + " contains no file$")]
  public void DirectoryContainsNoFile(string directory) {
    var path = workspace.Resolve(directory);
    Assert.That(Directory.Exists(path) ? Directory.GetFiles(path, "*", SearchOption.AllDirectories) : [], Is.Empty);
  }

  /// <summary>Compares the files of the two outputs byte for byte.</summary>
  [Then("^" + StepText.Quoted + " and " + StepText.Quoted + " are byte-identical between the two outputs$")]
  public void ByteIdentical(string first, string second) {
    foreach (var file in new[] { first, second })
      Assert.That(File.ReadAllBytes(workspace.Resolve("later/" + file)), Is.EqualTo(File.ReadAllBytes(workspace.Resolve("out/" + file))), file);
  }

  private static JsonObject Pair(JsonObject dashboard, string from, string to)
    => dashboard["pairs"]!.AsArray().OfType<JsonObject>().Single(pair => (string)pair["from"]! == from && (string)pair["to"]! == to);

  private JsonObject Dashboard() => JsonNode.Parse(File.ReadAllText(workspace.Resolve("out/dashboard.json")))!.AsObject();

  private static GateStore Store(string leg) => GateStore.Load(Path.Combine(leg, DashboardAggregator.GatesFolder), new Polypiler.Core.DiagnosticBag());

  private string? StateOn(string leg, string from, string to) {
    var store = Store(workspace.Resolve($"{this._tree}/{leg}"));
    return store.Pairs.Where(pair => pair.From == from && pair.To == to).Select(pair => GateStates.Name(store.StateOf(pair))).SingleOrDefault();
  }

  private void Write(string name) {
    workspace.Copy(Capabilities, "capabilities.json");
    DashboardTrees.Write(workspace.Path, name);
    this._tree = name;
  }

  private void Generate(string output) {
    var (stdout, stderr) = (new StringWriter(), new StringWriter());
    var exitCode = DashboardCommand.Run(["--runs", this._tree, "--commit", Commit, "--capabilities", "capabilities.json", "--out", output], stdout, stderr, workspace.Path);
    log.Add(new CommandResult(exitCode, stdout.ToString(), stderr.ToString()));
  }

}
