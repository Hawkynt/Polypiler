using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.C;

namespace Polypiler.Tests.Frontends.C;

/// <summary>
/// Test design 1, in small: the grammar against clang's verdicts on the small sources of
/// <c>tests/fixtures/c/snippets.txt</c> - one case per error path of the lexer and the parser, per
/// boundary of a constant's range and per equivalence class of declarator, statement and expression -
/// with the same rules as the fixtures: clang's place for PLY1300, the named construct for PLY1301.
/// </summary>
[TestFixture]
public sealed class CSnippetTests {

  private static IEnumerable<TestCaseData> Cases()
    => CFixture.Snippets.Select((snippet, index) => new TestCaseData(index).SetName($"snippet {index + 1:000}"));

  [TestCaseSource(nameof(Cases))]
  public void TheGrammar_DecidesAsClang(int index) {
    var (source, verdict, outside) = CFixture.Snippets[index];
    var result = CFrontend.Parse("s.c", source);
    var clang = verdict.Split(' ');
    if (outside is not null) {
      Assert.That(result.Diagnostics.Single().Code, Is.EqualTo(CFrontend.UnsupportedConstruct));
      Assert.That(result.Diagnostics[0].Message, Does.Contain(outside));
      if (clang[0] == "refused")
        Assert.That(result.Diagnostics[0].Line.ToString(System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(clang[1].Split(':')[0]));

      return;
    }

    var ours = result.Tree is not null ? "accepted" : $"refused {result.Diagnostics[0].Line}:{result.Diagnostics[0].Column}";
    Assert.That(ours, Is.EqualTo(clang[0] == "accepted" ? "accepted" : $"refused {clang[1]}"), source);
    if (result.Tree is null)
      Assert.That(result.Diagnostics.Single().Code, Is.EqualTo(CFrontend.SyntaxError));
  }

}
