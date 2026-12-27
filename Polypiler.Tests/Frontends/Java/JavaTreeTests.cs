using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Java;

namespace Polypiler.Tests.Frontends.Java;

/// <summary>
/// Test design 2: every fixture javac accepts at release 21 parses to the tree recorded in
/// <c>tests/fixtures/java/golden/trees</c> - every node with its kind, place and text - and every
/// recorded tree has its fixture.
/// </summary>
[TestFixture]
public sealed class JavaTreeTests {

  private static readonly string Trees = Path.Combine(JavaFixture.Directory, "golden", "trees");

  private static IEnumerable<string> Accepted()
    => JavaFixture.Verdicts.Where(verdict => verdict is { Release: 21, Accepted: true } && !JavaFixture.OutsideSubset.ContainsKey(verdict.File)).Select(verdict => verdict.File);

  [TestCaseSource(nameof(Accepted))]
  public void EveryAcceptedFixture_ParsesToTheRecordedTree(string file) {
    var result = JavaFrontend.Parse(file, File.ReadAllText(JavaFixture.PathOf(file)));
    var recorded = File.ReadAllText(Path.Combine(Trees, Path.GetFileNameWithoutExtension(file) + ".tree.golden")).ReplaceLineEndings("\n");
    Assert.That(result.Tree!.Print(), Is.EqualTo(recorded));
  }

  [Test]
  public void EveryRecordedTree_HasItsFixture()
    => Assert.That(Directory.GetFiles(Trees).Select(Path.GetFileName).Order(StringComparer.Ordinal),
      Is.EqualTo(Accepted().Select(file => Path.GetFileNameWithoutExtension(file) + ".tree.golden").Order(StringComparer.Ordinal)));

}
