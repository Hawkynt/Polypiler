using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests;

/// <summary>
/// The content the issues of the decision records demand beyond their numbering: one worked example per
/// dependence kind in ADR 0016 (#2214) and one example per fact status in ADR 0200 (#2219). Test design 4 of each.
/// </summary>
[TestFixture]
public sealed class DecisionRecordContentTests {

  /// <summary>The bold labels of the examples of a section of a record.</summary>
  private static string[] Labels(string path, string heading) {
    var section = Regex.Match(Read(path), @"(?ms)^### " + Regex.Escape(heading) + @"\s*$(.*?)(?=^##|\z)");
    Assert.That(section.Success, Is.True, heading);
    return [.. Regex.Matches(section.Groups[1].Value, @"(?m)^\*\*([^*]+)\*\*").Select(match => match.Groups[1].Value)];
  }

  [TestCase("ReadAfterWrite")]
  [TestCase("WriteAfterRead")]
  [TestCase("WriteAfterWrite")]
  [TestCase("Order")]
  [TestCase("Control")]
  public void EffectDependencies_HaveAWorkedExamplePerKind(string kind)
    => Assert.That(Labels("docs/adr/0016-effect-dependencies.md", "6. Worked examples"), Has.Some.StartsWith($"`{kind}`:"));

  [Test]
  public void EffectDependencies_HaveTheDisjointStoresExample()
    => Assert.That(Labels("docs/adr/0016-effect-dependencies.md", "6. Worked examples"), Has.Some.StartsWith("Independent:"));

  [TestCase("Proven")]
  [TestCase("Guarded")]
  [TestCase("Assumed")]
  [TestCase("Observed")]
  [TestCase("Hypothesised")]
  public void FactConfidence_HasAnExamplePerStatus(string status)
    => Assert.That(Labels("docs/adr/0200-fact-confidence.md", "5. Examples"), Has.Some.StartsWith($"`{status}`"));

}
