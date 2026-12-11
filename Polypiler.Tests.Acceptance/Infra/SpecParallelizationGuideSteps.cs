using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/spec-parallelization-guide.feature</c> (#2246): the six conditions of
/// <c>docs/architecture/PARALLELIZATION.md</c> as its sections, read by <see cref="MissingHeadings"/>, and its
/// relative links and those of <c>docs/README.md</c>, checked by <see cref="LinkErrors"/>.
/// </summary>
[Binding, Scope(Feature = "The parallelization guide")]
public sealed class SpecParallelizationGuideSteps {

  private const string Guide = "docs/architecture/PARALLELIZATION.md";

  private string _text = "";
  private List<string> _findings = [];
  private string _section = "";

  [Given("^docs/architecture/PARALLELIZATION.md$")]
  public void TheGuide() => this._text = Read(Guide);

  /// <summary>A copy of the guide whose section is renamed, so that no heading names it.</summary>
  [Given("^a fixture copy without \"([^\"]+)\"$")]
  public void CopyWithout(string heading) {
    var text = ReadLf(Guide);
    Assert.That(text, Does.Contain($"\n## {heading}\n"));
    this._text = text.Replace($"\n## {heading}\n", "\n## Something else\n");
  }

  [Given("^a fixture copy linking \"([^\"]+)\"$")]
  public void CopyLinking(string target) => this._text = Read(Guide) + $"\nSee [a record]({target}).\n";

  [When("^its headings are read$")]
  public void HeadingsAreRead() => this._findings = MissingHeadings(this._text, ParallelizationConditions);

  [When("^its links are checked$")]
  public void LinksAreChecked() => this._findings = LinkErrors(Guide, this._text);

  [When("^the section \"([^\"]+)\" is read$")]
  public void SectionIsRead(string heading) => this._section = Section(this._text, heading);

  [Then("^it has the headings (.+)$")]
  public void HasTheHeadings(string list) {
    var expected = Regex.Matches(list, "\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToArray();
    Assert.That(expected, Is.EqualTo(ParallelizationConditions));
    Assert.That(this._findings, Is.Empty);
    Assert.That(SectionHeadings(this._text).Where(expected.Contains), Is.EqualTo(expected), "in this order");
  }

  [Then("^DocumentationChecks.LinkErrors returns no missing target for it and docs/README.md$")]
  public void NoMissingTarget() {
    var readme = Read("docs/README.md");
    Assert.That(LinkErrors(Guide, this._text).Concat(LinkErrors("docs/README.md", readme)), Is.Empty);
    Assert.That(readme, Does.Contain("(architecture/PARALLELIZATION.md)"));
  }

  [Then("^the check names \"([^\"]+)\"$")]
  public void CheckNames(string heading) => Assert.That(this._findings, Is.EqualTo(new[] { heading }));

  [Then("^the finding names \"([^\"]+)\"$")]
  public void FindingNames(string target) => Assert.That(this._findings, Is.EqualTo(new[] { $"{Guide} -> {target}" }));

  [Then("^it allows integer arithmetic with wrapping$")]
  public void IntegerAllowed() => Assert.That(this._section, Does.Contain("**Integer arithmetic with wrapping**").And.Contain("may be reduced in parallel"));

  [Then("^it allows floating point only under a contract that permits reassociation, never by default$")]
  public void FloatOnlyUnderContract() {
    Assert.That(this._section, Does.Contain("**Floating point** is not associative"));
    Assert.That(this._section, Does.Contain("only under a contract that permits reassociation"));
    Assert.That(this._section, Does.Contain("a floating-point reduction stays sequential by default"));
  }

}
