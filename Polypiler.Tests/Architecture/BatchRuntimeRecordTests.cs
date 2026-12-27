using System.Linq;
using NUnit.Framework;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Architecture;

/// <summary>
/// The decision record on the primitives of the DOS Batch runtime (ADR 0303, #2232): its evidence records
/// the longest line of every script against the 127-character limit, measures every option, and every
/// option computes what the baseline computes; the documents it changed link only to what exists.
/// </summary>
[TestFixture]
public sealed class BatchRuntimeRecordTests {

  private const string Record = "docs/adr/0303-batch-runtime-primitives.md";
  private const string Fixtures = "docs/adr/evidence/0303/fixtures.md";

  private static string[][] Rows(string document)
    => [.. Read(document).Split('\n').Where(line => line.StartsWith('|')).Skip(2)
      .Select(line => line.Split('|').Select(cell => cell.Trim()).ToArray())];

  /// <summary>Test design 3: the longest line of every script is recorded and within the limit of COMMAND.COM.</summary>
  [Test]
  public void EveryScript_StaysWithinTheLineLimit() {
    var longest = Rows(Fixtures).Select(cells => int.Parse(cells[5], System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    Assert.That(longest, Is.Not.Empty);
    Assert.That(longest, Has.All.InRange(1, 127));
  }

  /// <summary>Test design 4: both options are measured on every fixture, and print what the baseline prints.</summary>
  [Test]
  public void EveryOption_IsMeasured_AndAgreesWithTheBaseline() {
    var rows = Rows(Fixtures);
    foreach (var fixture in rows.GroupBy(cells => cells[1])) {
      Assert.That(fixture.Select(cells => cells[2]), Is.EquivalentTo(new[] { "baseline", "option 1", "option 2" }), fixture.Key);
      Assert.That(fixture.Select(cells => cells[10]).Distinct().Count(), Is.EqualTo(1), fixture.Key);
    }
  }

  /// <summary>Measurement: the relative links of every document the record changed resolve.</summary>
  [TestCase(Record)]
  [TestCase("docs/adr/README.md")]
  [TestCase("docs/architecture/BACKENDS.md")]
  public void ChangedDocument_LinksResolve(string document) => Assert.That(LinkErrors(document, Read(document)), Is.Empty);

}
