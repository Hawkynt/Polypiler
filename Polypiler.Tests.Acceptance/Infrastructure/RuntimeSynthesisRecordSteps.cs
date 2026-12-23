using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Tooling.Ci;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infrastructure;

/// <summary>
/// The steps of <c>tests/features/infra/adr-runtime-synthesis.feature</c>: the decision record on runtime
/// synthesis (ADR 0301) is numbered in the legalization block, indexed, and linked from the section of
/// BACKENDS.md that states its contract; a link to a record that does not exist is caught.
/// </summary>
[Binding, Scope(Feature = "The decision record on runtime synthesis")]
public sealed class RuntimeSynthesisRecordSteps {

  private const string Backends = "docs/architecture/BACKENDS.md";

  private string _record = "";
  private string _fixture = "";
  private string _target = "";
  private IReadOnlyList<Diagnostic> _problems = [];
  private List<string> _linkErrors = [];

  /// <summary>The record on runtime synthesis, whose line after the title names its area.</summary>
  [Given("""^docs/adr holds the record with "([^"]+)"$""")]
  public void RecordWithArea(string area) {
    var records = Directory.GetFiles(Path.Combine(Root, "docs/adr"), "*-runtime-synthesis.md");
    Assert.That(records, Has.Length.EqualTo(1));
    this._record = Path.GetFileName(records[0]);
    var lines = File.ReadAllLines(records[0]).Where(line => line.Length > 0).ToArray();
    Assert.That(lines[1], Is.EqualTo(area));
  }

  /// <summary>Checks the numbering rule over the whole repository.</summary>
  [When("^AdrNumbering.Check runs over the repository$")]
  public void NumberingIsChecked() => this._problems = AdrNumbering.Check(Root);

  /// <summary>No record breaks the numbering rule.</summary>
  [Then("^it reports no PLY0075$")]
  public void NoProblem() => Assert.That(this._problems.Select(problem => $"{problem.Code}: {problem.Message}"), Is.Empty);

  /// <summary>The section of BACKENDS.md links the record, and the link resolves.</summary>
  [Then("""^BACKENDS.md has the section "([^"]+)" linking the record$""")]
  public void SectionLinksTheRecord(string heading) {
    var text = Read(Backends).ReplaceLineEndings("\n");
    var section = Regex.Match(text, $@"(?ms)^## {Regex.Escape(heading)}\n(?<body>.*?)(?=^## |\z)");
    Assert.That(section.Success, Is.True, $"no section '## {heading}'");
    Assert.That(section.Groups["body"].Value, Does.Contain($"](../adr/{this._record})"));
    Assert.That(LinkErrors(Backends, section.Groups["body"].Value), Is.Empty);
  }

  /// <summary>BACKENDS.md as it is, with one more link to a record that does not exist.</summary>
  [Given("""^a fixture copy of BACKENDS.md linking "([^"]+)"$""")]
  public void FixtureWithLink(string target) {
    this._target = target;
    this._fixture = Read(Backends) + $"\nSee [the missing record]({target}).\n";
  }

  /// <summary>Checks the relative links of the fixture as if it stood where BACKENDS.md stands.</summary>
  [When("^DocumentationChecks.LinkErrors runs over it$")]
  public void LinksAreChecked() => this._linkErrors = LinkErrors(Backends, this._fixture);

  /// <summary>The only error is the missing record, named with the document that links it.</summary>
  [Then("^it names the missing target$")]
  public void MissingTargetIsNamed() => Assert.That(this._linkErrors, Is.EqualTo(new[] { $"{Backends} -> {this._target}" }));

}
