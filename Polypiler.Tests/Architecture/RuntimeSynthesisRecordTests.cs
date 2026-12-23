using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Architecture;

/// <summary>
/// The decision record on runtime synthesis (ADR 0301, #2231): every outcome of its pipeline comes
/// with an example, and the documents it changed link only to what exists.
/// </summary>
[TestFixture]
public sealed class RuntimeSynthesisRecordTests {

  private const string Record = "docs/adr/0301-runtime-synthesis.md";

  /// <summary>Test design 4: each outcome a feature can take is stated with an example of it.</summary>
  [TestCase("native", "C#")]
  [TestCase("eliminated by proof", "escape analysis")]
  [TestCase("synthesized", "library")]
  [TestCase("emulated", "virtual memory")]
  [TestCase("refused", "PLY2851")]
  public void EveryOutcome_HasAnExample(string outcome, string example) {
    var item = Regex.Match(Read(Record).ReplaceLineEndings("\n"), $@"(?ms)^   - \*\*{Regex.Escape(outcome)}\*\* — (?<text>.*?)(?=^   - \*\*|^\d+\. |\z)");
    Assert.That(item.Success, Is.True, $"no outcome '{outcome}'");
    Assert.That(item.Groups["text"].Value, Does.Contain(example));
  }

  /// <summary>The worked example gives every runtime family of the DOS Batch backend one outcome of the record.</summary>
  [Test]
  public void WorkedExample_UsesOnlyTheOutcomesOfTheRecord() {
    var rows = Regex.Matches(Read(Record).ReplaceLineEndings("\n"), @"(?m)^\| [^|]+ \| (?<outcome>[^|]+) \| [^|]+ \|$")
      .Select(row => row.Groups["outcome"].Value.Trim())
      .SkipWhile(outcome => outcome != "Outcome").Skip(2).ToList();
    Assert.That(rows, Has.Count.GreaterThanOrEqualTo(10));
    Assert.That(rows, Has.All.Match("^(native|synthesized|refused|stays in the backend|eliminated|allocator synthesized)"));
  }

  /// <summary>Measurement: the relative links of every document the record changed resolve.</summary>
  [TestCase(Record)]
  [TestCase("docs/adr/README.md")]
  [TestCase("docs/architecture/BACKENDS.md")]
  [TestCase("docs/architecture/PIPELINE.md")]
  public void ChangedDocument_LinksResolve(string document) => Assert.That(LinkErrors(document, Read(document)), Is.Empty);

}
