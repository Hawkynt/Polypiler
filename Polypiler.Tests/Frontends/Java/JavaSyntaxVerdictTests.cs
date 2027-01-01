using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Java;

namespace Polypiler.Tests.Frontends.Java;

/// <summary>
/// Test design 1: the grammar against javac's syntax-phase verdicts on every fixture at release 17
/// and 21 - accepted where javac accepts, refused at javac's place where it refuses, and refused by
/// name (PLY2001) only where the fixture is valid Java outside the subset the grammar reads. A
/// semantic error never flips the verdict: the fixture of semantic errors is accepted.
/// </summary>
[TestFixture]
public sealed class JavaSyntaxVerdictTests {

  private static IEnumerable<TestCaseData> Cases()
    => JavaFixture.Verdicts.Select(verdict => new TestCaseData(verdict.Release, verdict.File).SetName($"javac {verdict.Release} {verdict.File}"));

  [TestCaseSource(nameof(Cases))]
  public void TheGrammar_DecidesAsJavac(int release, string file) {
    var javac = JavaFixture.Verdicts.Single(verdict => verdict.Release == release && verdict.File == file);
    var ours = JavaFixture.Decide(release, file);
    if (JavaFixture.OutsideSubset.ContainsKey(file)) {
      Assert.That(javac.Accepted, Is.True);
      Assert.That(ours.Key, Is.EqualTo(JavaFrontend.UnsupportedConstruct));
      return;
    }

    Assert.That(ours.ToString(), Is.EqualTo(javac.ToString()));
    Assert.That(ours.Key, Is.EqualTo(ours.Accepted ? "" : JavaFrontend.SyntaxError));
  }

}
