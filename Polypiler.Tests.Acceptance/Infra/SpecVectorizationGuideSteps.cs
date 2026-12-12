using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Reqnroll;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>
/// The steps of <c>tests/features/infra/spec-vectorization-guide.feature</c> (#2244): the six strategies of
/// <c>docs/architecture/VECTORIZATION.md</c> as its sections, read by <see cref="MissingHeadings"/>, the five
/// legality conditions each of them states, read by <see cref="MissingConditions"/>, and its relative links and
/// those of <c>docs/README.md</c>, checked by <see cref="LinkErrors"/>.
/// </summary>
[Binding, Scope(Feature = "The vectorization guide")]
public sealed class SpecVectorizationGuideSteps {

  private const string Guide = "docs/architecture/VECTORIZATION.md";

  private string _text = "";
  private List<string> _findings = [];

  [Given("^docs/architecture/VECTORIZATION.md$")]
  public void TheGuide() => this._text = ReadLf(Guide);

  /// <summary>A copy of the guide whose section is renamed, so that no heading names it.</summary>
  [Given("^a fixture copy without \"([^\"]+)\"$")]
  public void CopyWithout(string heading) {
    var text = ReadLf(Guide);
    Assert.That(text, Does.Contain($"\n## {heading}\n"));
    this._text = text.Replace($"\n## {heading}\n", "\n## Something else\n");
  }

  [Given("^a fixture copy linking \"([^\"]+)\"$")]
  public void CopyLinking(string target) => this._text = ReadLf(Guide) + $"\nSee [a rule]({target}).\n";

  [When("^its headings are read$")]
  public void HeadingsAreRead() => this._findings = MissingHeadings(this._text, VectorizationStrategies);

  [When("^its links are checked$")]
  public void LinksAreChecked() => this._findings = LinkErrors(Guide, this._text);

  [When("^the conditions of every strategy are read$")]
  public void ConditionsAreRead()
    => this._findings = [.. VectorizationStrategies.SelectMany(strategy => MissingConditions(Section(this._text, strategy), VectorizationConditions).Select(condition => $"{strategy}: {condition}"))];

  [Then("^it has the headings (.+)$")]
  public void HasTheHeadings(string list) {
    var expected = Quoted(list);
    Assert.That(expected, Is.EqualTo(VectorizationStrategies));
    Assert.That(this._findings, Is.Empty);
    Assert.That(SectionHeadings(this._text).Where(expected.Contains), Is.EqualTo(expected), "in this order");
  }

  [Then("^DocumentationChecks.LinkErrors returns no missing target for it and docs/README.md$")]
  public void NoMissingTarget() {
    var readme = ReadLf("docs/README.md");
    Assert.That(LinkErrors(Guide, this._text).Concat(LinkErrors("docs/README.md", readme)), Is.Empty);
    Assert.That(readme, Does.Contain("(architecture/VECTORIZATION.md)"));
  }

  [Then("^the check names \"([^\"]+)\"$")]
  public void CheckNames(string heading) => Assert.That(this._findings, Is.EqualTo(new[] { heading }));

  [Then("^the finding names \"([^\"]+)\"$")]
  public void FindingNames(string target) => Assert.That(this._findings, Is.EqualTo(new[] { $"{Guide} -> {target}" }));

  [Then("^each strategy states (.+)$")]
  public void EachStrategyStates(string list) {
    Assert.That(Quoted(list), Is.EqualTo(VectorizationConditions));
    Assert.That(this._findings, Is.Empty);
  }

  [Then("^floating-point reductions are never reassociated by default$")]
  public void FloatReductionsStayInOrder() {
    var conditions = Section(this._text, "The five conditions");
    Assert.That(conditions, Does.Contain("only under a contract that permits it"));
    Assert.That(conditions, Does.Contain("never reassociated by default"));
    Assert.That(Section(this._text, "Vector<T>"), Does.Contain("a floating-point reduction never uses"));
    Assert.That(Section(this._text, "SWAR"), Does.Contain("**Floating point:** never."));
  }

  private static string[] Quoted(string list) => [.. Regex.Matches(list, "\"([^\"]+)\"").Select(match => match.Groups[1].Value)];

}
