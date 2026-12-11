using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tooling.Ci;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/adr-effect-dependencies.feature</c> (#2214): ADR 0016 is numbered
/// and indexed by <see cref="AdrNumbering"/>, and the links of IR.md and the record resolve by
/// <see cref="LinkErrors"/>, which also names a dangling one.
/// </summary>
[Binding, Scope(Feature = "The decision record on effect dependencies")]
public sealed class AdrEffectDependenciesSteps {

  private const string Record = "docs/adr/0016-effect-dependencies.md";

  private readonly Dictionary<string, string> _documents = new(StringComparer.Ordinal);
  private IReadOnlyList<string> _problems = [];

  /// <summary>The record exists and states its area and what it builds on.</summary>
  [Given("^docs/adr holds the record with \"([^\"]+)\" and \"Builds on: ([^\"]+)\"$")]
  public void RecordWithAreaAndBase(string area, string basis) {
    var text = Read(Record).ReplaceLineEndings("\n");
    Assert.That(text, Does.Contain("\n" + area + "\n"));
    Assert.That(text, Does.Match(@"\| Builds on \| " + basis + @"\b"));
  }

  /// <summary>Checks the numbering of every record of the repository.</summary>
  [When("^AdrNumbering.Check runs over the repository$")]
  public void NumberingRuns() => this._problems = [.. AdrNumbering.Check(Root).Select(problem => $"{problem.Code}: {problem.Message}")];

  /// <summary>No record breaks the rule.</summary>
  [Then("^it reports no PLY0075$")]
  public void NoProblem() => Assert.That(this._problems, Is.Empty);

  /// <summary>The architecture guide of the IR, which links the record.</summary>
  [Given("^docs/architecture/IR.md after the change$")]
  public void IrGuide() {
    this._documents["docs/architecture/IR.md"] = Read("docs/architecture/IR.md");
    Assert.That(this._documents["docs/architecture/IR.md"], Does.Contain("../adr/0016-effect-dependencies.md"));
  }

  /// <summary>Checks the links of the guide and of the record.</summary>
  [When("^DocumentationChecks.LinkErrors runs over it and the record$")]
  public void LinksOfGuideAndRecord() {
    this._documents[Record] = Read(Record);
    this.LinksRun();
  }

  /// <summary>Every link resolves.</summary>
  [Then("^it returns no missing target$")]
  public void NoMissingTarget() => Assert.That(this._problems, Is.Empty);

  /// <summary>A copy of the record with one link to a record that does not exist.</summary>
  [Given("^a fixture copy of the record linking \"([^\"]+)\"$")]
  public void CopyWithDanglingLink(string target) => this._documents[Record] = Read(Record) + $"\nSee [the missing record]({target}).\n";

  /// <summary>Checks the links of the documents of the scenario.</summary>
  [When("^DocumentationChecks.LinkErrors runs over it$")]
  public void LinksRun() => this._problems = [.. this._documents.SelectMany(document => LinkErrors(document.Key, document.Value))];

  /// <summary>The one finding names the record and the target.</summary>
  [Then("^it names the source and the missing target$")]
  public void NamesSourceAndTarget() => Assert.That(this._problems, Is.EqualTo(new[] { Record + " -> 0012-missing.md" }));

}
