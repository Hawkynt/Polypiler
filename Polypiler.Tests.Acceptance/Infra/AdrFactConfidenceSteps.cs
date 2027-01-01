using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Tooling.Ci;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/adr-fact-confidence.feature</c> (#2219): ADR 0200 is numbered and
/// indexed by <see cref="AdrNumbering"/>, PIPELINE.md lists the five fact statuses, and
/// <see cref="LinkErrors"/> names a dangling link of a copy of PIPELINE.md.
/// </summary>
[Binding, Scope(Feature = "The decision record on fact confidence")]
public sealed class AdrFactConfidenceSteps {

  private const string Record = "docs/adr/0200-fact-confidence.md";

  private const string Pipeline = "docs/architecture/PIPELINE.md";

  private string _pipeline = "";
  private IReadOnlyList<string> _problems = [];

  /// <summary>The record exists and states its area.</summary>
  [Given("^docs/adr holds the record with \"([^\"]+)\"$")]
  public void RecordWithArea(string area) => Assert.That(Read(Record).ReplaceLineEndings("\n"), Does.Contain("\n" + area + "\n"));

  /// <summary>Checks the numbering of every record of the repository.</summary>
  [When("^AdrNumbering.Check runs over the repository$")]
  public void NumberingRuns() => this._problems = [.. AdrNumbering.Check(Root).Select(problem => $"{problem.Code}: {problem.Message}")];

  /// <summary>No record breaks the rule.</summary>
  [Then("^it reports no PLY0075$")]
  public void NoProblem() => Assert.That(this._problems, Is.Empty);

  /// <summary>The fact paragraph of PIPELINE.md has one item per status, each as code.</summary>
  [Then("^PIPELINE.md lists the statuses (.+)$")]
  public void PipelineListsStatuses(string list) {
    var statuses = Regex.Split(list, ", | and ");
    var items = Regex.Matches(Read(Pipeline), @"(?m)^- `(\w+)`: ").Select(match => match.Groups[1].Value).ToArray();
    Assert.That(statuses, Has.Length.EqualTo(5));
    Assert.That(items, Is.SupersetOf(statuses));
  }

  /// <summary>A copy of PIPELINE.md with one link to a record that does not exist.</summary>
  [Given("^a fixture copy of PIPELINE.md linking \"([^\"]+)\"$")]
  public void CopyWithDanglingLink(string target) => this._pipeline = Read(Pipeline) + $"\nSee [the missing record]({target}).\n";

  /// <summary>Checks the links of the copy.</summary>
  [When("^DocumentationChecks.LinkErrors runs over it$")]
  public void LinksRun() => this._problems = LinkErrors(Pipeline, this._pipeline);

  /// <summary>The one finding names the missing target.</summary>
  [Then("^it names the missing target$")]
  public void NamesMissingTarget() => Assert.That(this._problems, Is.EqualTo(new[] { Pipeline + " -> ../adr/0299-missing.md" }));

}
