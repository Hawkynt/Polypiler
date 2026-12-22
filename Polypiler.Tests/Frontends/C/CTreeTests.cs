using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.C;
using Polypiler.Core.Frontends.C.Syntax;

namespace Polypiler.Tests.Frontends.C;

/// <summary>
/// Test design 2: every fixture clang accepts and the grammar reads parses to the tree recorded in
/// <c>tests/fixtures/c/golden/trees</c> - every node with its kind, place and text - and every
/// recorded tree has its fixture. The two fixtures of nesting at clang's limits would record trees of
/// megabytes; their depth is counted instead.
/// </summary>
[TestFixture]
public sealed class CTreeTests {

  private static readonly string Trees = Path.Combine(CFixture.Directory, "golden", "trees");

  private static IEnumerable<string> Accepted()
    => CFixture.Verdicts.Where(verdict => verdict.Accepted && !CFixture.OutsideSubset.ContainsKey(verdict.File) && !verdict.File.StartsWith("Nested", StringComparison.Ordinal)).Select(verdict => verdict.File);

  [TestCaseSource(nameof(Accepted))]
  public void EveryAcceptedFixture_ParsesToTheRecordedTree(string file) {
    var result = CFrontend.Parse(file, File.ReadAllText(Path.Combine(CFixture.Syntax, file)));
    var recorded = File.ReadAllText(Path.Combine(Trees, Path.GetFileNameWithoutExtension(file) + ".tree.golden")).ReplaceLineEndings("\n");
    Assert.That(result.Tree!.Print(), Is.EqualTo(recorded));
  }

  [Test]
  public void EveryRecordedTree_HasItsFixture()
    => Assert.That(Directory.GetFiles(Trees).Select(Path.GetFileName).Order(StringComparer.Ordinal),
      Is.EqualTo(Accepted().Select(file => Path.GetFileNameWithoutExtension(file) + ".tree.golden").Order(StringComparer.Ordinal)));

  [TestCase("NestedBlocks.c", CKind.Compound, 2048)]
  [TestCase("NestedExpression.c", CKind.Parenthesized, 1000)]
  public void ANestingFixture_NestsAsDeepAsItsSource(string file, CKind kind, int depth) {
    var node = CFrontend.Parse(file, File.ReadAllText(Path.Combine(CFixture.Syntax, file))).Tree!;
    var deepest = 0;
    var stack = new Stack<(CNode Node, int Depth)>([(node, 0)]);
    while (stack.Count > 0) {
      var (current, count) = stack.Pop();
      count += current.Kind == kind ? 1 : 0;
      deepest = Math.Max(deepest, count);
      foreach (var child in current.Children)
        stack.Push((child, count));
    }

    Assert.That(deepest, Is.EqualTo(depth));
  }

}
