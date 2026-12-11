using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Ci;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/adr-recognition-and-selection.feature</c> (ADR 0400, #2193) and
/// <c>tests/features/infra/adr-capability-levels.feature</c> (ADR 0302, #2198): the records' numbering
/// and index rows, the guides that link them, and the numbering rule on fixture repositories.
/// </summary>
[Binding]
[Scope(Feature = "The decision record on recognition and selection")]
[Scope(Feature = "The decision record on capability levels")]
public sealed class ArchitectureRecordSteps(ScenarioWorkspace workspace) {

  private readonly List<string> _records = [];
  private readonly List<string> _documents = [];
  private string _root = Root;
  private List<string> _problems = [];
  private List<string> _linkErrors = [];

  /// <summary>Finds the records whose line after the title is the given one.</summary>
  [Given("^docs/adr holds the new record with the line " + StepText.Quoted + "$")]
  public void RecordWithLine(string line) {
    foreach (var path in Directory.GetFiles(Path.Combine(Root, "docs/adr"), "*.md").Order(StringComparer.Ordinal))
      if (Regex.IsMatch(File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal), @"\A[^\n]*\n\n" + Regex.Escape(line) + "\n"))
        this._records.Add(Path.GetFileName(path));

    Assert.That(this._records, Is.Not.Empty, line);
  }

  /// <summary>Runs the numbering rule over the repository.</summary>
  [When("^AdrNumbering.Check runs over the repository$")]
  public void CheckRepository() => this.Check(Root);

  /// <summary>Runs the numbering rule over the fixture of the scenario.</summary>
  [When("^AdrNumbering.Check runs over the fixture$")]
  public void CheckFixture() => this.Check(this._root);

  /// <summary>No problem at all.</summary>
  [Then("^it reports no PLY0075$")]
  public void NoProblem() => Assert.That(this._problems, Is.Empty);

  /// <summary>One of the records found has an index row with the status and the issue.</summary>
  [Then("^docs/adr/README.md lists the record with status " + StepText.Quoted + @" and issue #(\d+)$")]
  public void IndexRow(string status, int issue) {
    var index = ReadLf("docs/adr/README.md");
    var rows = this._records.Select(record => Regex.Match(index, @"(?m)^\| \[\d{4}\]\(" + Regex.Escape(record) + @"\) \|[^|]+\| (?<status>[^|]+) \| (?<issue>[^|]+) \|$"))
      .Where(row => row.Success).ToList();
    Assert.That(rows.Any(row => row.Groups["status"].Value.Trim() == status && row.Groups["issue"].Value.Contains($"[#{issue}]", StringComparison.Ordinal)),
      $"no row with status {status} and issue #{issue} among {string.Join(", ", this._records)}");
  }

  /// <summary>The two guides #2193 changes.</summary>
  [Given("^docs/architecture/PIPELINE.md and docs/architecture/SEMANTIC-RECOVERY.md after the change$")]
  public void PipelineAndRecovery() => this._documents.AddRange(["docs/architecture/PIPELINE.md", "docs/architecture/SEMANTIC-RECOVERY.md"]);

  /// <summary>The targets guide #2198 changes.</summary>
  [Given("^docs/architecture/TARGETS.md after the change$")]
  public void Targets() => this._documents.Add("docs/architecture/TARGETS.md");

  /// <summary>Checks the links of the documents and of the recognition record.</summary>
  [When("^DocumentationChecks.LinkErrors runs over both and over the record$")]
  public void LinksOfGuidesAndRecord() {
    this._documents.Add("docs/adr/0400-recognition-and-selection.md");
    this.Links();
  }

  /// <summary>Checks the links of the documents.</summary>
  [When("^DocumentationChecks.LinkErrors runs over it$")]
  public void Links() {
    foreach (var path in this._documents)
      this._linkErrors.AddRange(LinkErrors(path, ReadLf(path)));
  }

  /// <summary>Every relative link resolves.</summary>
  [Then("^it returns no missing target$")]
  public void NoMissingTarget() => Assert.That(this._linkErrors, Is.Empty);

  /// <summary>The gate sentence of #2162 step A is gone from the pipeline guide.</summary>
  [Then("^PIPELINE.md no longer contains the sentence " + StepText.Quoted + "$")]
  public void SentenceGone(string sentence) => Assert.That(ReadLf("docs/architecture/PIPELINE.md"), Does.Not.Contain(StepText.Unescape(sentence)));

  /// <summary>Every level is a heading of the targets guide.</summary>
  [Then("^the file contains the headings " + StepText.Quoted + ", " + StepText.Quoted + ", " + StepText.Quoted + ", " + StepText.Quoted + ", " + StepText.Quoted + " and " + StepText.Quoted + "$")]
  public void LevelHeadings(string first, string second, string third, string fourth, string fifth, string sixth)
    => Assert.That(Headings(ReadLf("docs/architecture/TARGETS.md")), Is.SupersetOf(new[] { first, second, third, fourth, fifth, sixth }));

  /// <summary>A repository whose record 0015 names an area of another block.</summary>
  [Given(@"^a fixture repository whose record (\d{4}) says " + StepText.Quoted + "$")]
  public void RecordOutsideItsBlock(string number, string line) => this.Fixture(
    ($"docs/adr/{number}-misplaced.md", $"# ADR {number} - Misplaced\n\n{line}\n"),
    ("docs/adr/README.md", $"| [{number}]({number}-misplaced.md) | Misplaced |\n"));

  /// <summary>A repository with two records of one number.</summary>
  [Given(@"^a fixture repository with two records numbered (\d{4})$")]
  public void TwoRecords(string number) => this.Fixture(
    ($"docs/adr/{number}-one.md", $"# ADR {number} - One\n\nArea: legalization\n"),
    ($"docs/adr/{number}-two.md", $"# ADR {number} - Two\n\nArea: legalization\n"),
    ("docs/adr/README.md", $"| [{number}]({number}-one.md) | One |\n| [{number}]({number}-two.md) | Two |\n"));

  /// <summary>The one problem names the block of the record's area.</summary>
  [Then(@"^it reports PLY0075 naming the block (\d{4})-(\d{4})$")]
  public void NamesTheBlock(string first, string last)
    => Assert.That(this._problems, Has.Exactly(1).Matches<string>(problem => problem.StartsWith("PLY0075: ", StringComparison.Ordinal) && problem.Contains($"block {first}–{last}", StringComparison.Ordinal)));

  /// <summary>The one problem names the number for each of its two records.</summary>
  [Then(@"^it reports PLY0075 naming the number (\d{4}) twice$")]
  public void NamesTheNumberTwice(string number)
    => Assert.That(this._problems, Has.Exactly(1).Matches<string>(problem => problem.StartsWith("PLY0075: ", StringComparison.Ordinal)
      && Regex.Matches(problem, number).Count == 3 && problem.Contains($"{number}-one.md and {number}-two.md", StringComparison.Ordinal)));

  private void Fixture(params (string Path, string Text)[] files) {
    foreach (var (path, text) in files)
      workspace.Write(path, text);

    this._root = workspace.Path;
  }

  private void Check(string root) => this._problems = [.. AdrNumbering.Check(root).Select(problem => $"{problem.Code}: {problem.Message}")];

}
