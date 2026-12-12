using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using static Polypiler.Tests.Support.DocumentationChecks;

namespace Polypiler.Tests.Documentation;

/// <summary>The guide of the recovery levels (#2221): its levels, its links and its undefined values.</summary>
[TestFixture]
public sealed class RecoveryLevelsTests {

  private const string Guide = "docs/architecture/RECOVERY-LEVELS.md";

  /// <summary>Test design 1: the six levels are present, in order.</summary>
  [Test]
  public void TheGuide_HasEveryLevel_InOrder() {
    var text = Read(Guide);
    Assert.That(MissingLevelHeadings(text, RecoveryLevels), Is.Empty);
    var positions = RecoveryLevels.Select(level => text.IndexOf("## " + level, System.StringComparison.Ordinal)).ToList();
    Assert.That(positions, Is.Ordered);
  }

  /// <summary>Test design 2: a missing level is named, and a heading that only starts with the same digits does not count.</summary>
  [TestCase("## Level 0 — a\n## Level 1\n## Level 2\n## Level 4\n## Level 5\n", new[] { "Level 3" })]
  [TestCase("## Level 0\n## Level 1\n## Level 2\n## Level 3\n## Level 4\n## Level 50\n", new[] { "Level 5" })]
  [TestCase("", new[] { "Level 0", "Level 1", "Level 2", "Level 3", "Level 4", "Level 5" })]
  public void MissingLevels_AreNamed(string markdown, string[] missing) => Assert.That(MissingLevelHeadings(markdown, RecoveryLevels), Is.EqualTo(missing));

  /// <summary>Test design 3: a dangling link in a copy of the guide is found; the guide itself has none.</summary>
  [Test]
  public void DanglingLink_IsFound() {
    Assert.That(LinkErrors(Guide, Read(Guide)), Is.Empty);
    Assert.That(LinkErrors(Guide, Read(Guide) + "\n[gone](NO-SUCH-GUIDE.md)\n"), Is.EqualTo(new[] { Guide + " -> NO-SUCH-GUIDE.md" }));
  }

  /// <summary>Test design 4: undef, poison and freeze each have a row with a meaning, a written form and an example.</summary>
  [TestCase("undef")]
  [TestCase("poison")]
  [TestCase("freeze")]
  public void UndefinedValue_IsDefinedWithAnExample(string kind) {
    var row = Regex.Match(Read(Guide), $@"(?m)^\| `{kind}` \|(?<cells>.+)\|\s*$");
    Assert.That(row.Success, Is.True, kind);
    var cells = row.Groups["cells"].Value.Split('|').Select(cell => cell.Trim()).ToList();
    Assert.That(cells, Has.Count.EqualTo(3));
    Assert.That(cells, Has.All.Not.Empty);
  }

}
