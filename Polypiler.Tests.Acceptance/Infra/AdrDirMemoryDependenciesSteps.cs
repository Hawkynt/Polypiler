using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Ci;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/adr-dir-memory-dependencies.feature</c> (#2215): ADR 0201 is numbered in
/// the analysis block and indexed, its evidence measures both prototyped options on the largest and the smallest
/// fixture, and <see cref="AdrNumbering"/> refuses an analysis record outside the block 0200–0299.
/// </summary>
[Binding, Scope(Feature = "The DIR memory-dependency record")]
public sealed class AdrDirMemoryDependenciesSteps(ScenarioWorkspace workspace) {

  private const string Record = "docs/adr/0201-dir-memory-dependencies.md";

  private string _root = Root;
  private IReadOnlyList<string> _problems = [];

  /// <summary>The record exists and states its area.</summary>
  [Given("^docs/adr holds the record with \"([^\"]+)\"$")]
  public void RecordWithArea(string area) => Assert.That(Read(Record).ReplaceLineEndings("\n"), Does.Contain("\n" + area + "\n"));

  /// <summary>A tree holding one analysis record numbered outside its block.</summary>
  [Given("^a fixture record (\\d{4}) with \"([^\"]+)\"$")]
  public void FixtureRecord(string number, string area) {
    workspace.Write($"adr/docs/adr/{number}-wrong-block.md", $"# ADR {number} - Wrong block\n\n{area}\n");
    workspace.Write("adr/docs/adr/README.md", $"| [{number}]({number}-wrong-block.md) | Wrong block |\n");
    this._root = Path.Combine(workspace.Path, "adr");
  }

  /// <summary>Checks the numbering of every record of the repository or of the fixture.</summary>
  [When("^AdrNumbering.Check runs over the (repository|fixture)$")]
  public void NumberingRuns(string tree) => this._problems = [.. AdrNumbering.Check(tree == "fixture" ? this._root : Root).Select(problem => $"{problem.Code}: {problem.Message}")];

  /// <summary>No record breaks the rule.</summary>
  [Then("^it reports no PLY0075$")]
  public void NoProblem() => Assert.That(this._problems, Is.Empty);

  /// <summary>Test design 3 and 4 of #2215: one timing row per prototyped option for the largest and the smallest fixture.</summary>
  [Then("^its evidence folder measures options 1 and 3 on the largest and the smallest fixture$")]
  public void EvidenceRows() {
    var table = Read("docs/adr/evidence/0201/measurements.md").ReplaceLineEndings("\n").Split('\n');
    foreach (var fixture in new[] { "wide/OperatorsWide.cs", "interop/Missing.cs" })
      foreach (var option in new[] { "option 1", "option 3" })
        Assert.That(table.Count(line => line.StartsWith($"| {fixture} |", StringComparison.Ordinal) && line.Contains($"| {option} |", StringComparison.Ordinal) && IsTimingRow(line)), Is.EqualTo(1), $"{fixture} {option}");
  }

  /// <summary>A row of the construction table, the widest of the file; the precision and forwarding rows are narrower.</summary>
  private static bool IsTimingRow(string line) => line.Split('|').Length > 15;

  /// <summary>Exactly one finding, for the record, naming the analysis block.</summary>
  [Then("^it reports PLY0075 naming the block (\\d{4})-(\\d{4})$")]
  public void NamesTheBlock(string first, string last)
    => Assert.That(this._problems, Has.Exactly(1).Matches<string>(problem => problem.StartsWith("PLY0075: ", StringComparison.Ordinal) && problem.Contains($"block {first}–{last}", StringComparison.Ordinal)));

}
