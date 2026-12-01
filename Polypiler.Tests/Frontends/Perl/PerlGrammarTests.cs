using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.Frontends.Perl.Syntax;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// The Perl parser of #1616 against the trees recorded from the parser it is being generated from:
/// every fixture parses to the tree recorded in <c>tests/fixtures/perl/golden/trees</c> - every node
/// with every property and line, and the constants its <c>use constant</c> and constant subs declare -
/// or refuses with the recorded message. A generated parser must reproduce these byte for byte.
/// </summary>
[TestFixture]
public sealed class PerlGrammarTests {

  private static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures");

  private static readonly string Trees = Path.Combine(Fixtures, "perl", "golden", "trees");

  /// <summary>The Perl fixtures, relative to <c>tests/fixtures</c>: the frontend's programs and modules.</summary>
  private static IEnumerable<string> FixtureNames()
    => Directory.EnumerateFiles(Path.Combine(Fixtures, "perl", "frontend"), "*", SearchOption.AllDirectories)
      .Where(file => Path.GetExtension(file) is ".pl" or ".pm")
      .Select(path => Path.GetRelativePath(Fixtures, path).Replace('\\', '/')).Order(StringComparer.Ordinal);

  /// <summary>The tree and the constants of a source on text form, or the error that refuses it.</summary>
  private static string Outcome(string file, string source) {
    try {
      var (document, constants) = PerlGrammarParser.ParseWithConstants(file, source);
      var text = new StringBuilder(PerlTreeText.Of(document));
      foreach (var (name, value) in constants.OrderBy(pair => pair.Key, StringComparer.Ordinal)) {
        text.Append("constant ");
        text.Append(name);
        text.Append(": ");
        text.Append(PerlTreeText.Shape(value!)).Append('\n');
      }

      return text.ToString();
    } catch (PerlSyntaxException exception) {
      return $"line {exception.Line}: {exception.Message}\n";
    } catch (PerlUnsupportedException exception) {
      return $"line {exception.Line}: unsupported: {exception.Construct}\n";
    }
  }

  /// <summary>Scenario: every fixture parses to the recorded tree, with the recorded constants.</summary>
  [TestCaseSource(nameof(FixtureNames))]
  public void EveryFixture_ParsesToTheRecordedTree(string name) {
    var tree = Outcome(Path.Combine(Fixtures, name), File.ReadAllText(Path.Combine(Fixtures, name)));
    var recorded = File.ReadAllText(Path.Combine(Trees, name.Replace('/', '_') + ".tree.golden")).ReplaceLineEndings("\n");
    Assert.That(tree, Is.EqualTo(recorded));
  }

  /// <summary>Every recorded tree belongs to a fixture.</summary>
  [Test]
  public void EveryRecordedTree_HasItsFixture()
    => Assert.That(Directory.GetFiles(Trees).Select(Path.GetFileName).Order(StringComparer.Ordinal), Is.EqualTo(FixtureNames().Select(name => name.Replace('/', '_') + ".tree.golden")));

}
