using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Acornima;
using Acornima.Ast;
using NUnit.Framework;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The trees of the JavaScript fixtures, recorded from the parser as it stands: every <c>.js</c> the
/// repository carries parses as a script or a module to the tree recorded in
/// <c>tests/fixtures/javascript/golden/trees</c> - every node with every property and position - or
/// refuses with the recorded parse error. These are the behavior the generated parser of #1679 must
/// reproduce byte for byte.
/// </summary>
[TestFixture]
public sealed class JsGrammarTests {

  private static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures");

  private static readonly string Trees = Path.Combine(Fixtures, "javascript", "golden", "trees");

  /// <summary>The JavaScript fixtures, relative to <c>tests/fixtures</c>: every <c>.js</c> the repository carries.</summary>
  private static IEnumerable<string> FixtureNames()
    => Directory.EnumerateFiles(Fixtures, "*.js", SearchOption.AllDirectories)
      .Select(path => Path.GetRelativePath(Fixtures, path).Replace('\\', '/')).Order(StringComparer.Ordinal);

  /// <summary>
  /// The reading of the frontend as it stands: a script first, a module when the script fails, and
  /// the error of the attempt that got further when both do - the rule of
  /// <c>JavaScriptFrontend.Parse</c>.
  /// </summary>
  internal static string Outcome(string source) {
    var parser = new Parser(new ParserOptions { EcmaVersion = EcmaVersion.ES2022 });
    try {
      return JsTreeText.Of(parser.ParseScript(source));
    } catch (ParseErrorException asScript) {
      try {
        return JsTreeText.Of(parser.ParseModule(source));
      } catch (ParseErrorException asModule) {
        var failure = (asModule.Error?.Index ?? -1) > (asScript.Error?.Index ?? -1) ? asModule : asScript;
        return $"error: {failure.Message} at {failure.Error!.LineNumber}:{failure.Error.Column}\n";
      }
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

  /// <summary>Records the trees from the parser as it stands - the recording step of #1679, never the gate.</summary>
  [Test, Explicit("records the fixture trees")]
  public void Record() {
    Directory.CreateDirectory(Trees);
    foreach (var name in FixtureNames()) {
      var tree = Outcome(File.ReadAllText(Path.Combine(Fixtures, name)));
      File.WriteAllText(Path.Combine(Trees, name.Replace('/', '_') + ".tree.golden"), tree);
    }
  }

}
