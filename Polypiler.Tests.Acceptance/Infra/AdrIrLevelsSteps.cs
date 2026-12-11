using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tooling.Ci;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/adr-ir-levels.feature</c>: the record of the IR levels
/// supersedes ADR 0009 in part, <see cref="AdrNumbering"/> holds the index to it, and the guides link
/// to it. A fixture repository is written into the scenario's workspace.
/// </summary>
[Binding, Scope(Feature = "The decision record on IR levels")]
public sealed class AdrIrLevelsSteps(ScenarioWorkspace workspace) {

  /// <summary>The record of the IR levels, relative to the repository.</summary>
  public const string Record = "docs/adr/0015-ir-levels.md";

  private static readonly string[] _guides = ["docs/architecture/IR.md", "docs/architecture/PIPELINE.md", "docs/architecture/MACHINE-IR.md"];

  private readonly string _root = PrototypeFixture.RepositoryRoot;
  private string _fixtureRecord = "";
  private string[] _problems = [];
  private List<string> _linkErrors = [];

  /// <summary>The record of the repository claims the supersession.</summary>
  [Given("^the new record with " + StepText.Quoted + "$")]
  public void NewRecord(string claim) {
    Assert.That(claim, Is.EqualTo("Supersedes in part: ADR 0009"));
    Assert.That(AdrNumbering.Supersessions(File.ReadAllText(Path.Combine(this._root, Record))), Is.EqualTo(new[] { (9, true) }));
  }

  /// <summary>The index row of ADR 0009 names the record after the phrase.</summary>
  [Given("^docs/adr/README.md whose row 0009 says " + StepText.Quoted + " the new record$")]
  public void IndexRow(string phrase) {
    var row = File.ReadLines(Path.Combine(this._root, AdrNumbering.Index)).Single(line => line.StartsWith("| [0009]", System.StringComparison.Ordinal));
    Assert.That(row, Does.Contain(phrase + " [0015](0015-ir-levels.md)"));
  }

  /// <summary>Writes a fixture repository whose record 0020 claims a supersession of ADR 0009.</summary>
  [Given("^a fixture repository whose record 0020 says " + StepText.Quoted + "$")]
  public void FixtureRecord(string claim) {
    workspace.Write("docs/adr/0009-tree.md", "# ADR 0009 - Tree\n\nArea: foundation\n");
    workspace.Write("docs/adr/0020-levels.md", $"# ADR 0020 - Levels\n\nArea: foundation\n\n{claim}\n");
    this._fixtureRecord = claim;
  }

  /// <summary>Writes the fixture's index with the given status in row 0009.</summary>
  [Given("^whose index row 0009 still says " + StepText.Quoted + "$")]
  public void FixtureIndex(string status) {
    Assert.That(this._fixtureRecord, Is.Not.Empty);
    workspace.Write(AdrNumbering.Index, $"| [0009](0009-tree.md) | Tree | {status} | - |\n| [0020](0020-levels.md) | Levels | accepted | - |\n");
  }

  /// <summary>Runs the numbering check over the repository or over the scenario's fixture.</summary>
  [When("^AdrNumbering.Check runs over the (repository|fixture)$")]
  public void Check(string which)
    => this._problems = [.. AdrNumbering.Check(which == "repository" ? this._root : workspace.Path).Select(problem => $"{problem.Code}: {problem.Message}")];

  /// <summary>No finding at all.</summary>
  [Then("^it reports no PLY0075$")]
  public void NoFinding() => Assert.That(this._problems, Is.Empty);

  /// <summary>Exactly the one finding.</summary>
  [Then("^it reports PLY0075 " + StepText.Quoted + "$")]
  public void Finding(string message) => Assert.That(this._problems, Is.EqualTo(new[] { "PLY0075: " + StepText.Unescape(message) }));

  /// <summary>Each guide links to the record.</summary>
  [Given("^IR.md, PIPELINE.md and MACHINE-IR.md after the change$")]
  public void Guides() {
    foreach (var guide in _guides)
      Assert.That(Read(guide), Does.Contain("(../adr/0015-ir-levels.md)"), guide);
  }

  /// <summary>Collects the missing relative link targets of the guides and the record.</summary>
  [When("^DocumentationChecks.LinkErrors runs over them and the record$")]
  public void LinkCheck() => this._linkErrors = [.. _guides.Append(Record).SelectMany(path => LinkErrors(path, Read(path)))];

  /// <summary>No link is missing its target.</summary>
  [Then("^it returns no missing target$")]
  public void NoMissingTarget() => Assert.That(this._linkErrors, Is.Empty);

}
