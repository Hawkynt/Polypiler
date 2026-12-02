using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The trees of the Kotlin fixtures, recorded from the parser as it stands: every fixture parses to the
/// tree recorded in <c>tests/fixtures/kotlin/golden/trees</c> - every node with every property and
/// position - or refuses with the recorded message. These are the behavior the generated parser of
/// #1643 must reproduce byte for byte.
/// </summary>
[TestFixture]
public sealed class KotlinGrammarTests {

  private static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures");

  private static readonly string Trees = Path.Combine(Fixtures, "kotlin", "golden", "trees");

  /// <summary>The Kotlin fixtures, relative to <c>tests/fixtures</c>: every <c>.kt</c> the repository carries.</summary>
  private static IEnumerable<string> FixtureNames()
    => Directory.EnumerateFiles(Fixtures, "*.kt", SearchOption.AllDirectories)
      .Select(path => Path.GetRelativePath(Fixtures, path).Replace('\\', '/')).Order(StringComparer.Ordinal);

  /// <summary>The tree of a source on text form, or the error that refuses it.</summary>
  private static string Outcome(string source) {
    try {
      return KotlinTreeText.Of(KotlinParser.Parse(source));
    } catch (KotlinSyntaxException exception) {
      return $"{exception.At}: {exception.Reason}\n";
    }
  }

  /// <summary>Scenario: every fixture parses to the recorded tree.</summary>
  [TestCaseSource(nameof(FixtureNames))]
  public void EveryFixture_ParsesToTheRecordedTree(string name) {
    var tree = Outcome(File.ReadAllText(Path.Combine(Fixtures, name)));
    var recorded = File.ReadAllText(Path.Combine(Trees, name.Replace('/', '_') + ".tree.golden")).ReplaceLineEndings("\n");
    Assert.That(tree, Is.EqualTo(recorded));
  }

  /// <summary>Every recorded tree belongs to a fixture.</summary>
  [Test]
  public void EveryRecordedTree_HasItsFixture()
    => Assert.That(Directory.GetFiles(Trees).Select(Path.GetFileName).Order(StringComparer.Ordinal), Is.EqualTo(FixtureNames().Select(name => name.Replace('/', '_') + ".tree.golden")));

}
