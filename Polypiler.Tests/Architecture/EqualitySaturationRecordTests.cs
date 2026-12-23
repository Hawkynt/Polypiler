using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Architecture;

/// <summary>
/// The decision record on equality saturation (ADR 0304, #2228): its evidence records both outcomes of
/// the budget and one result per fixture over the repeated runs, and the documents it changed link only
/// to what exists.
/// </summary>
[TestFixture]
public sealed class EqualitySaturationRecordTests {

  private const string Record = "docs/adr/0304-equality-saturation.md";
  private const string Evidence = "docs/adr/evidence/0304/";

  /// <summary>The cells of the data rows of a Markdown table, the header and the rule skipped.</summary>
  private static string[][] Rows(string document)
    => [.. Read(document).Split('\n').Where(line => line.StartsWith('|')).Skip(2)
      .Select(line => line.Split('|').Select(cell => cell.Trim()).ToArray())];

  /// <summary>Test design 3: on the largest fixture the budget is once exhausted and once enough to saturate.</summary>
  [Test]
  public void BudgetBoundary_RecordsBothOutcomes() {
    var outcomes = Rows(Evidence + "budget-boundary.md").Select(cells => cells[3]).ToArray();
    Assert.That(outcomes, Does.Contain("WorkBudget").And.Contain("Saturated"));
  }

  /// <summary>Test design 4: every fixture extracts one form over the repeated runs, in both engines.</summary>
  [Test]
  public void EveryFixture_HasOneResultHash() {
    var rows = Rows(Evidence + "saturation.md");
    Assert.That(rows, Has.Length.GreaterThanOrEqualTo(48));
    Assert.That(rows.Select(cells => cells[10]), Has.All.EqualTo("1"));
    Assert.That(rows.Select(cells => cells[11]), Has.All.EqualTo("0"));
  }

  /// <summary>Every table of the evidence the record cites is there.</summary>
  [Test]
  public void Record_CitesEveryTableOfItsEvidence() {
    var cited = Regex.Matches(Read(Record), @"\]\(evidence/0304/(?<file>[a-z0-9-]+\.(md|yaml))\)").Select(match => match.Groups["file"].Value).Distinct();
    Assert.That(cited, Is.SupersetOf(new[] { "saturation.md", "extraction-cost.md", "recognized-forms.md", "budget-boundary.md", "algebra.md", "slowmul.yaml" }));
  }

  /// <summary>Measurement: the relative links of every document the record changed resolve.</summary>
  [TestCase(Record)]
  [TestCase("docs/adr/README.md")]
  [TestCase("docs/prd/05-semantics-and-recovery.md")]
  public void ChangedDocument_LinksResolve(string document) => Assert.That(LinkErrors(document, Read(document)), Is.Empty);

}
