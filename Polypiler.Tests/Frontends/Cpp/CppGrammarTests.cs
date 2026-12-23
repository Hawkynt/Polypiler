using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Cpp;
using Polypiler.Core.Frontends.Cpp.Syntax;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Cpp;

/// <summary>
/// The trees of the C++ fixtures, recorded from the parser as it stands: every <c>.cpp</c> the
/// repository carries parses to the tree recorded in <c>tests/fixtures/cpp/golden/trees</c> - every
/// node with every property and position - or refuses with the recorded diagnostic. These are the
/// behavior the generated parser of #1645 must reproduce byte for byte.
/// </summary>
[TestFixture]
public sealed class CppGrammarTests {

  private static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures");

  private static readonly string Trees = Path.Combine(Fixtures, "cpp", "golden", "trees");

  /// <summary>The C++ fixtures, relative to <c>tests/fixtures</c>: every <c>.cpp</c> the repository carries.</summary>
  private static IEnumerable<string> FixtureNames()
    => Directory.EnumerateFiles(Fixtures, "*.cpp", SearchOption.AllDirectories)
      .Select(path => Path.GetRelativePath(Fixtures, path).Replace('\\', '/')).Order(StringComparer.Ordinal);

  /// <summary>The tree of a source on text form, or the diagnostic that refuses it.</summary>
  private static string Outcome(string name, string source) {
    try {
      return CppTreeText.Of(CppGrammarParser.Parse(name, CppLexer.Tokenize(name, source)));
    } catch (CppDiagnosticException exception) {
      return $"{exception.Diagnostic}\n";
    }
  }

  /// <summary>Scenario: every fixture parses to the recorded tree.</summary>
  [TestCaseSource(nameof(FixtureNames))]
  public void EveryFixture_ParsesToTheRecordedTree(string name) {
    var tree = Outcome(name, File.ReadAllText(Path.Combine(Fixtures, name)));
    var recorded = File.ReadAllText(Path.Combine(Trees, name.Replace('/', '_') + ".tree.golden")).ReplaceLineEndings("\n");
    Assert.That(tree, Is.EqualTo(recorded));
  }

  /// <summary>Every recorded tree belongs to a fixture.</summary>
  [Test]
  public void EveryRecordedTree_HasItsFixture()
    => Assert.That(Directory.GetFiles(Trees).Select(Path.GetFileName).Order(StringComparer.Ordinal), Is.EqualTo(FixtureNames().Select(name => name.Replace('/', '_') + ".tree.golden")));

  /// <summary>Records the trees from the parser as it stands - the recording step of #1645, never the gate.</summary>
  [Test, Explicit("records the fixture trees")]
  public void Record() {
    Directory.CreateDirectory(Trees);
    foreach (var name in FixtureNames()) {
      var tree = Outcome(name, File.ReadAllText(Path.Combine(Fixtures, name)));
      File.WriteAllText(Path.Combine(Trees, name.Replace('/', '_') + ".tree.golden"), tree);
    }
  }

}
