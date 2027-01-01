using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.C;

namespace Polypiler.Tests.Frontends.C;

/// <summary>
/// Test design 1: the grammar against clang's verdicts (<c>-std=c17 -fsyntax-only</c>) on every
/// fixture - accepted where clang accepts, refused with PLY1300 at the line and column of clang's first
/// error where it refuses, and refused by name (PLY1301) only where the fixture is C outside the subset
/// the grammar reads: then clang accepts it, or refuses it in C17 on the same line.
/// </summary>
[TestFixture]
public sealed class CSyntaxVerdictTests {

  private static IEnumerable<TestCaseData> Cases()
    => CFixture.Verdicts.Select(verdict => new TestCaseData(verdict.File).SetName($"clang {verdict.File}"));

  [TestCaseSource(nameof(Cases))]
  public void TheGrammar_DecidesAsClang(string file) {
    var clang = CFixture.Verdicts.Single(verdict => verdict.File == file);
    var (ours, message) = CFixture.Decide(file);
    if (CFixture.OutsideSubset.TryGetValue(file, out var construct)) {
      Assert.That(ours.Code, Is.EqualTo(CFrontend.UnsupportedConstruct));
      Assert.That(message, Does.Contain(construct));
      if (!clang.Accepted)
        Assert.That(ours.Line, Is.EqualTo(clang.Line));

      return;
    }

    Assert.That(ours.ToString(), Is.EqualTo(clang.ToString()), message);
    Assert.That(ours.Code, Is.EqualTo(ours.Accepted ? "" : CFrontend.SyntaxError));
  }

  [Test]
  public void EveryNamedConstruct_HasItsFixture()
    => Assert.That(CFixture.OutsideSubset.Keys, Is.SubsetOf(CFixture.Verdicts.Select(verdict => verdict.File)));

}
