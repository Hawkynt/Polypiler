using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Ci;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/adr-dir-representation.feature</c>: ADR 0100 is numbered in the
/// ir block, indexed and has its evidence folder; <see cref="AdrNumbering"/> refuses evidence that belongs
/// to no record. A fixture repository is written into the scenario's workspace.
/// </summary>
[Binding, Scope(Feature = "The DIR representation record")]
public sealed class AdrDirRepresentationSteps(ScenarioWorkspace workspace) {

  /// <summary>The record of the DIR representation, relative to the repository.</summary>
  public const string Record = "docs/adr/0100-dir-representation.md";

  private readonly string _root = PrototypeFixture.RepositoryRoot;
  private string[] _problems = [];

  /// <summary>The record exists in the ir block with its area line.</summary>
  [Given("^docs/adr holds the record with " + StepText.Quoted + "$")]
  public void RecordWithArea(string area) {
    // ReadAllLines ends a line at CR LF as at LF, so the area line compares the same in a Windows checkout.
    Assert.That(File.ReadAllLines(Path.Combine(this._root, Record)).Take(3), Does.Contain(area));
    Assert.That(AdrNumbering.Blocks.Single(block => block.Areas.Contains("ir")).First, Is.EqualTo(100));
  }

  /// <summary>Writes a fixture with an evidence folder and no record of its number.</summary>
  [Given(@"^a fixture docs/adr/evidence/0150/ with no record 0150$")]
  public void EvidenceWithoutRecord() {
    workspace.Write("docs/adr/0100-dir.md", "# ADR 0100\n\nArea: ir\n");
    workspace.Write(AdrNumbering.Index, "| [0100](0100-dir.md) | DIR | accepted | - |\n");
    workspace.Write("docs/adr/evidence/0150/measurements.md", "| Option | Construction |\n");
  }

  /// <summary>Runs the numbering check over the repository or over the scenario's fixture.</summary>
  [When("^AdrNumbering.Check runs over the (repository|fixture)$")]
  public void Check(string which)
    => this._problems = [.. AdrNumbering.Check(which == "repository" ? this._root : workspace.Path).Select(problem => $"{problem.Code}: {problem.Message}")];

  /// <summary>No finding at all.</summary>
  [Then("^it reports no PLY0075$")]
  public void NoFinding() => Assert.That(this._problems, Is.Empty);

  /// <summary>The record's evidence folder holds the measurement table of both options.</summary>
  [Then("^docs/adr/evidence/ holds a folder named after the record's number with the measurement table$")]
  public void EvidenceFolder() {
    var table = File.ReadAllLines(Path.Combine(this._root, "docs/adr/evidence/0100/measurements.md"));
    Assert.That(table, Has.Some.Contains("Construction µs"));
    // Test design 3 and 4 of #2205: the largest and the smallest fixture, each with one row per option.
    foreach (var fixture in new[] { "wide/OperatorsWide.cs", "interop/Missing.cs" })
      foreach (var option in new[] { "arena", "records" })
        Assert.That(table.Count(line => line.StartsWith($"| {fixture} |", System.StringComparison.Ordinal) && line.Contains($"| {option} |", System.StringComparison.Ordinal)), Is.EqualTo(1), $"{fixture} {option}");
  }

  /// <summary>Exactly the one finding, for the evidence folder.</summary>
  [Then("^it reports PLY0075 for the evidence folder$")]
  public void EvidenceFinding()
    => Assert.That(this._problems, Is.EqualTo(new[] { "PLY0075: docs/adr/evidence/0150 holds the evidence of no record: there is no record 0150" }));

}
