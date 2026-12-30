using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/spec-target-execution-guide.feature</c> (#2236): the six decisions of
/// <c>docs/architecture/TARGET-EXECUTION.md</c> as its sections, read by <see cref="MissingHeadings"/>, its
/// relative links and those of <c>docs/README.md</c>, checked by <see cref="LinkErrors"/>, and the worked
/// example of <c>COMMAND.COM</c> with its primitives, storage and limits.
/// </summary>
[Binding, Scope(Feature = "The target execution guide")]
public sealed class SpecTargetExecutionGuideSteps {

  private const string Guide = "docs/architecture/TARGET-EXECUTION.md";

  private string _text = "";
  private List<string> _findings = [];
  private string _section = "";

  [Given("^docs/architecture/TARGET-EXECUTION.md$")]
  public void TheGuide() => this._text = ReadLf(Guide);

  /// <summary>A copy of the guide whose section is renamed, so that no heading names it.</summary>
  [Given("^a fixture copy without \"([^\"]+)\"$")]
  public void CopyWithout(string heading) {
    var text = ReadLf(Guide);
    Assert.That(text, Does.Contain($"\n## {heading}\n"));
    this._text = text.Replace($"\n## {heading}\n", "\n## Something else\n");
  }

  [Given("^a fixture copy linking \"([^\"]+)\"$")]
  public void CopyLinking(string target) => this._text = ReadLf(Guide) + $"\nSee [a record]({target}).\n";

  [When("^its headings are read$")]
  public void HeadingsAreRead() => this._findings = MissingHeadings(this._text, TargetExecutionDecisions);

  [When("^its links are checked$")]
  public void LinksAreChecked() => this._findings = LinkErrors(Guide, this._text);

  [When("^the section \"([^\"]+)\" is read$")]
  public void SectionIsRead(string heading) => this._section = Section(this._text, heading);

  [Then("^it has the headings (.+)$")]
  public void HasTheHeadings(string list) {
    var expected = Regex.Matches(list, "\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToArray();
    Assert.That(expected, Is.EqualTo(TargetExecutionDecisions));
    Assert.That(this._findings, Is.Empty);
    Assert.That(SectionHeadings(this._text).Where(expected.Contains), Is.EqualTo(expected), "in this order");
  }

  [Then("^DocumentationChecks.LinkErrors returns no missing target for it and docs/README.md$")]
  public void NoMissingTarget() {
    var readme = ReadLf("docs/README.md");
    Assert.That(LinkErrors(Guide, this._text).Concat(LinkErrors("docs/README.md", readme)), Is.Empty);
    Assert.That(readme, Does.Contain("(architecture/TARGET-EXECUTION.md)"));
  }

  [Then("^the check names \"([^\"]+)\"$")]
  public void CheckNames(string heading) => Assert.That(this._findings, Is.EqualTo(new[] { heading }));

  [Then("^the finding names \"([^\"]+)\"$")]
  public void FindingNames(string target) => Assert.That(this._findings, Is.EqualTo(new[] { $"{Guide} -> {target}" }));

  /// <summary>Each primitive is named as code in the table of primitives.</summary>
  [Then("^it states the primitives (.+)$")]
  public void StatesThePrimitives(string list) {
    var primitives = Section(this._section.Replace("\n### ", "\n## "), "Primitives");
    Assert.That(primitives, Is.Not.Empty, "no subsection 'Primitives'");
    foreach (var name in Regex.Matches(list, "\"([^\"]+)\"").Select(match => match.Groups[1].Value))
      Assert.That(primitives, Does.Contain($"| `{name}`"), name);
  }

  [Then("^it states the storage as environment variables within the environment space$")]
  public void StatesTheStorage() {
    var storage = Section(this._section.Replace("\n### ", "\n## "), "Storage");
    Assert.That(storage, Does.Contain("environment variable").And.Contain("32 768 bytes").And.Contain("environment space"));
  }

  [Then("^it states the limit of 127 characters per line$")]
  public void StatesTheLineLimit() {
    var limits = Section(this._section.Replace("\n### ", "\n## "), "Limits");
    Assert.That(limits, Does.Contain("127 characters"));
  }

}
