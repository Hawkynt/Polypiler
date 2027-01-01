using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Core.Verification.Gates;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Tooling.Report;
using Polypiler.Tooling.Report;
using Reqnroll;
using static Polypiler.Tests.Tooling.Report.CapabilityMatrixFixtures;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/infra-docs-capmatrix.feature</c> (#182). Every fixture report of
/// <c>tests/fixtures/infra/capmatrix/</c> is copied into the scenario's workspace as
/// <c>&lt;name&gt;.capabilities.json</c>; the command lines run the real <c>polypiler-tooling</c> there,
/// and "the page is generated" runs the same command in process into <c>index.html</c>. Expected cells
/// and counts are the scenarios' own, written by hand.
/// </summary>
[Binding, Scope(Feature = "Capability matrix browser")]
public sealed class CapabilityMatrixSteps(ScenarioWorkspace workspace) {

  private string _report = "";
  private string _before = "";
  private string _link = "";

  /// <summary>Copies the fixtures and checks the languages of one.</summary>
  [Given("^the report " + StepText.Quoted + " with the languages (.+)$")]
  public void ReportWithLanguages(string name, string languages) {
    var report = this.Copy(name);
    Assert.That(report.Pairs.SelectMany(pair => new[] { pair.From, pair.To }).Distinct(), Is.EqualTo(languages.Replace(" and ", ", ", StringComparison.Ordinal).Split(", ")));
  }

  /// <summary>Checks two pairs of the chosen report.</summary>
  [Given("^([a-z]+)/([^ ]+) to ([a-z]+)/([^ ]+) at " + StepText.Quoted + " and ([a-z]+)/([^ ]+) to ([a-z]+)/([^ ]+) at " + StepText.Quoted + "$")]
  public void TwoPairs(string from1, string source1, string to1, string target1, string state1, string from2, string source2, string to2, string target2, string state2) {
    var report = this.Loaded();
    Assert.That(GateStates.Name(report.StateOf(from1, source1, to1, target1)), Is.EqualTo(state1));
    Assert.That(GateStates.Name(report.StateOf(from2, source2, to2, target2)), Is.EqualTo(state2));
  }

  /// <summary>Copies the fixtures and chooses one.</summary>
  [Given("^the report " + StepText.Quoted + "$")]
  public void Report(string name) => this.Copy(name);

  /// <summary>Copies the fixtures and checks a pair of one.</summary>
  [Given("^the report " + StepText.Quoted + " where ([a-z]+)/([^ ]+) to ([a-z]+)/([^ ]+) is at " + StepText.Quoted + "$")]
  public void ReportWhere(string name, string from, string source, string to, string target, string state)
    => Assert.That(GateStates.Name(this.Copy(name).StateOf(from, source, to, target)), Is.EqualTo(state));

  /// <summary>Copies the fixtures and checks that one claims a state with no evidence.</summary>
  [Given("^the report " + StepText.Quoted + " claiming ([a-z]+) to ([a-z]+) at " + StepText.Quoted + " without evidence$")]
  public void ReportClaiming(string name, string from, string to, string state) {
    this.Copy(name);
    var claim = Build(name).Pairs.Single(pair => pair.From == from && pair.To == to);
    Assert.That((GateStates.Name(claim.State), claim.Evidence), Is.EqualTo((state, (string?)null)));
  }

  /// <summary>Copies the fixtures, generates the page of one into a file and keeps its text.</summary>
  [Given("^" + StepText.Quoted + " generated from " + StepText.Quoted + "$")]
  public void GeneratedFrom(string file, string name) {
    this.Copy(name);
    this.Generate(file);
    this._before = File.ReadAllText(workspace.Resolve(file));
  }

  /// <summary>Generates the page of the chosen report into <c>index.html</c>, in process.</summary>
  [When("^the page is generated$")]
  public void PageGenerated() => this.Generate("index.html");

  /// <summary>Generates the page twice, into <c>index.html</c> and <c>again.html</c>.</summary>
  [When("^the page is generated twice$")]
  public void PageGeneratedTwice() {
    this.Generate("index.html");
    this.Generate("again.html");
  }

  /// <summary>Parses the page as XML and resolves every fragment link against its ids.</summary>
  [Then("^" + StepText.Quoted + " is well-formed and every fragment link resolves$")]
  public void WellFormed(string file) {
    var page = CapabilityMatrixPage.Parse(File.ReadAllText(workspace.Resolve(file)));
    Assert.That(page.Fragments, Is.Not.Empty);
    Assert.That(page.Dangling, Is.Empty);
  }

  /// <summary>Counts the rows and columns of data cells.</summary>
  [Then(@"^the grid has (\d+) rows and (\d+) columns of data cells$")]
  public void GridSize(int rows, int columns) {
    var page = this.Page();
    Assert.That(page.Rows, Has.Count.EqualTo(rows));
    Assert.That(page.Rows.Select(row => row.Elements("td").Count()), Is.All.EqualTo(columns));
  }

  /// <summary>Checks the text of a cell and remembers its link.</summary>
  [Then("^the cell in row " + StepText.Quoted + ", column " + StepText.Quoted + " reads " + StepText.Quoted + "$")]
  public void CellReads(string row, string column, string text) {
    var cell = this.Page().Cell(row, column);
    Assert.That(cell.Value, Is.EqualTo(text));
    this._link = (string?)cell.Element("a")?.Attribute("href") ?? "";
  }

  /// <summary>Checks the link of the cell read last.</summary>
  [Then("^it links to " + StepText.Quoted + "$")]
  public void LinksTo(string href) => Assert.That(this._link, Is.EqualTo(href));

  /// <summary>Checks the counts of three legend rows.</summary>
  [Then("^the legend counts (\\d+) " + StepText.Quoted + ", (\\d+) " + StepText.Quoted + " and (\\d+) " + StepText.Quoted + " cells$")]
  public void LegendCounts(int first, string firstState, int second, string secondState, int third, string thirdState) {
    var rows = this.Page().All("table").Single(table => (string?)table.Attribute("class") == "legend").Element("tbody")!.Elements("tr")
      .ToDictionary(row => row.Elements("td").First().Value, row => int.Parse(row.Elements("td").Last().Value, System.Globalization.CultureInfo.InvariantCulture));
    Assert.That((rows[firstState], rows[secondState], rows[thirdState]), Is.EqualTo((first, second, third)));
  }

  /// <summary>Checks that the page has no section of an id.</summary>
  [Then("^the page contains no detail section " + StepText.Quoted + "$")]
  public void NoDetailSection(string id) => Assert.That(this.Page().ById(id), Is.Null);

  /// <summary>Checks the states of the rows of a detail section.</summary>
  [Then("^the detail section " + StepText.Quoted + " has (\\d+) rows with the states " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void DetailRows(string id, int count, string first, string second) {
    var rows = this.Page().ById(id)!.Descendants("tbody").Single().Elements("tr").Select(row => row.Elements("td").ElementAt(2).Value).ToList();
    Assert.That(rows, Is.EqualTo(new[] { first, second }).And.Count.EqualTo(count));
  }

  /// <summary>Checks that a file kept the text it had when it was generated.</summary>
  [Then("^" + StepText.Quoted + " is unchanged$")]
  public void Unchanged(string file) => Assert.That(File.ReadAllText(workspace.Resolve(file)), Is.EqualTo(this._before));

  /// <summary>Compares the two generated pages byte for byte.</summary>
  [Then("^both pages are byte-identical$")]
  public void ByteIdentical() => Assert.That(File.ReadAllBytes(workspace.Resolve("again.html")), Is.EqualTo(File.ReadAllBytes(workspace.Resolve("index.html"))));

  /// <summary>Checks the page for scripts and for network references; the evidence references of these fixtures name no URL.</summary>
  [Then("^the page contains no \"script\" element and no \"http\" reference outside evidence links$")]
  public void NoScriptNoNetwork() {
    var page = this.Page();
    Assert.That(page.All("script"), Is.Empty);
    Assert.That(page.Text, Does.Not.Contain("http").And.Not.Contain("src="));
  }

  private CapabilityMatrixPage Page() => CapabilityMatrixPage.Parse(File.ReadAllText(workspace.Resolve("index.html")));

  private CapabilityReport Loaded() => CapabilityReport.Load(File.OpenRead(workspace.Resolve(this._report)));

  private CapabilityReport Copy(string name) {
    foreach (var fixture in Names)
      workspace.Copy(PathOf(fixture), fixture + ".capabilities.json");
    this._report = name + ".capabilities.json";
    return Build(name);
  }

  private void Generate(string file) {
    var (output, error) = (new StringWriter(), new StringWriter());
    var exitCode = CapabilityMatrixCommand.Run(["--report", this._report, "--out", file], output, error, workspace.Path);
    Assert.That((exitCode, error.ToString()), Is.EqualTo((0, "")));
  }

}
