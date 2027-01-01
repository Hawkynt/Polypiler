using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// <see cref="IrTree.Nodes(IrExpr)"/> and <see cref="IrTree.Nodes(IrStmt)"/> give every node once, in
/// pre-order, whatever other walks are under way or were left early (#4121): the walks share their stacks.
/// </summary>
[TestFixture]
public sealed class IrTreeNodesTests {

  private static IrExpr Number(int value) => new IrConst(IrType.I32, value);

  /// <summary>The order as its definition says it, by plain recursion.</summary>
  private static IEnumerable<IrExpr> Defined(IrExpr expression) => expression switch {
    IrLambda lambda => [lambda, .. Defined(lambda.Body)],
    IrBlockValue block => [block, .. Defined(block.Body), .. Defined(block.Value)],
    _ => [expression, .. IrTree.Operands(expression).SelectMany(Defined)]
  };

  private static IEnumerable<IrExpr> Defined(IrStmt statement) => statement is IrBlock block
    ? block.Statements.SelectMany(Defined)
    : [.. IrTree.Expressions(statement).SelectMany(Defined), .. IrTree.Blocks(statement).SelectMany(Defined)];

  private static void AssertSame(IEnumerable<IrExpr> actual, IEnumerable<IrExpr> expected)
    => Assert.That(actual.SequenceEqual(expected, ReferenceEqualityComparer.Instance), Is.True);

  private static IEnumerable<TestCaseData> Fixtures => [
    .. LinqFixtures.CSharpFixtures.Select(file => new TestCaseData("linq", file)),
    .. ExceptionFixtures.Calls().Select(call => call.File).Distinct().Select(file => new TestCaseData("exceptions", file)),
    .. CollectionFixtures.Calls().Select(call => call.File).Distinct().Select(file => new TestCaseData("collections", file)),
    .. ClassFixtures.Calls().Select(call => call.File).Distinct().Select(file => new TestCaseData("classes", file))
  ];

  /// <summary>Real modules: loops, branches, exceptions, lambdas and calls in the order of the definition.</summary>
  [TestCaseSource(nameof(Fixtures))]
  public void EveryBodyOfAFixture_IsWalkedInTheOrderOfTheDefinition(string kind, string file) {
    var module = kind switch {
      "linq" => LinqFixtures.Imported(file),
      "exceptions" => ExceptionFixtures.Imported(file),
      "collections" => CollectionFixtures.Imported(file),
      _ => ClassFixtures.Imported(file)
    };
    foreach (var function in module.Functions)
      AssertSame(IrTree.Nodes(function.Body), Defined(function.Body));
  }

  [Test]
  public void ALeaf_IsItsOnlyNode() {
    var leaf = Number(1);
    Assert.That(IrTree.Nodes(leaf), Is.EqualTo(new[] { leaf }));
  }

  [Test]
  public void AnEmptyBlock_HasNoNodes() => Assert.That(IrTree.Nodes(new IrBlock([])), Is.Empty);

  /// <summary>A block value gives itself, the nodes of its statements, then those of its value.</summary>
  [Test]
  public void ABlockValue_GivesItsStatementsBeforeItsValue() {
    var (first, value) = (Number(1), Number(2));
    var block = new IrBlockValue(new IrBlock([new IrExprStmt(first)]), value);
    Assert.That(IrTree.Nodes(block), Is.EqualTo(new[] { block, first, value }));
  }

  /// <summary>The walks inside the loop over another walk have stacks of their own, more of them at a time than a thread keeps.</summary>
  [TestCase(1)]
  [TestCase(8)]
  [TestCase(9)]
  [TestCase(20)]
  public void WalksInsideAWalk_DoNotDisturbIt(int depth) {
    IrExpr sum = new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Add, Number(1), Number(2)), Number(3));
    var expected = Defined(sum).ToList();

    void Walk(int left) {
      var seen = new List<IrExpr>();
      foreach (var node in IrTree.Nodes(sum)) {
        if (seen.Count == 1 && left > 1)
          Walk(left - 1);

        seen.Add(node);
      }

      AssertSame(seen, expected);
    }

    Walk(depth);
    AssertSame(IrTree.Nodes(sum), expected);
  }

  /// <summary>A walk left at its first node leaves nothing behind for the next one, which may take its stack.</summary>
  [Test]
  public void AWalkLeftEarly_LeavesNothingForTheNext() {
    IrExpr sum = new IrBinary(IrBinaryOp.Add, Number(1), Number(2));
    Assert.That(IrTree.Nodes(sum).Skip(1).First(), Is.SameAs(((IrBinary)sum).Left));
    var leaf = Number(3);
    Assert.That(IrTree.Nodes(leaf), Is.EqualTo(new[] { leaf }));
  }

  /// <summary>One sequence enumerated twice gives the nodes twice.</summary>
  [Test]
  public void ASequence_CanBeEnumeratedAgain() {
    var nodes = IrTree.Nodes(new IrBinary(IrBinaryOp.Add, Number(1), Number(2)));
    Assert.That(nodes.Count(), Is.EqualTo(3));
    Assert.That(nodes.Count(), Is.EqualTo(3));
  }

  /// <summary>Blocks of as many statements as a kept stack holds, and of one more, which needs a stack that is not kept.</summary>
  [TestCase(1024)]
  [TestCase(1025)]
  [TestCase(5000)]
  public void ALongBlock_IsWalkedWhole(int statements) {
    var block = new IrBlock([.. Enumerable.Range(0, statements).Select(index => new IrExprStmt(Number(index)))]);
    for (var round = 0; round < 2; ++round)
      Assert.That(IrTree.Nodes(block).Cast<IrConst>().Select(node => (int)node.Value), Is.EqualTo(Enumerable.Range(0, statements)));
  }

  /// <summary>A tree a recursion could not walk: its depth is on the heap.</summary>
  [Test]
  public void ADeepTree_IsWalkedWhole() {
    var tree = Number(0);
    for (var level = 0; level < 100_000; ++level)
      tree = new IrUnary(IrUnaryOp.Negate, tree);

    Assert.That(IrTree.Nodes(tree).Count(), Is.EqualTo(100_001));
  }

}
