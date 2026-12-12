using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Core.Optimize.Saturation;
using Polypiler.Core.Recognize;

namespace Polypiler.Tests.Optimize.Saturation;

/// <summary>The parts of O0602 (#2229): the regions, the terms, the graph's limits, the recognizers as appliers and the walk of a function.</summary>
[TestFixture]
public sealed class SaturationEngineTests {

  private static readonly IrLocal _x = new("x", IrType.U32);
  private static readonly IrLocal _w = new("w", IrType.U64);

  private static IrExpr X => new IrLocalRef(_x);

  private static IrConst U(long value) => new(IrType.U32, value);

  private static IrConst Count(int value) => new(IrType.I32, value);

  private static CostModel Narrow => EqualitySaturationTests.Profile("narrow");

  private static IrFunction Function(params IrStmt[] statements) => new("F", true, IrType.U32, [_x, _w], [], new IrBlock([.. statements]));

  private static SaturationResult Run(IrFunction function, IReadOnlyList<IrRule>? rules = null)
    => O0602EqualitySaturation.Run(function, Narrow, Objective.Balanced, 1_000_000, rules, rules is null ? null : () => new RuleContext(function, RuleTarget.Neutral));

  [Test]
  public void Negation_Complement_Conversion_RotationAndPopCount_AreOperationsOfARegion() {
    IrExpr[] operations = [
      new IrUnary(IrUnaryOp.Negate, new IrLocalRef(new IrLocal("s", IrType.I32))),
      new IrUnary(IrUnaryOp.BitNot, X),
      new IrConvert(IrType.U64, X, IrConversion.Wrap),
      new IrIntrinsic(IrIntrinsicOp.RotateLeft, IrType.U32, [X, Count(3)]),
      new IrIntrinsic(IrIntrinsicOp.PopCount, IrType.I32, [X])
    ];
    Assert.Multiple(() => {
      foreach (var operation in operations) {
        Assert.That(SaturationTerms.InRegion(operation), Is.True, operation.ToString());
        var leaves = new List<IrLocal>();
        var term = SaturationTerms.Term(operation, leaves);
        Assert.That(term, Is.Not.Null);
        var graph = new EGraph();
        var root = graph.Add(term!);
        var node = graph.NodesOf(root)[0];
        Assert.That(node.OperatorName, Is.Not.Empty);
        Assert.That(SaturationTerms.Expression(node, [.. IrTree.Operands(operation)]).Type, Is.EqualTo(operation.Type));
        Assert.That(term!.ToString(), Is.Not.Empty);
      }
    });
  }

  [Test]
  public void ACheckedConversion_ADivisionAndAnEnum_AreNoRegion() {
    var color = IrType.Enum(new IrEnumType("Color", IrType.U32, []));
    var hue = new IrLocal("hue", color);
    Assert.Multiple(() => {
      Assert.That(SaturationTerms.IsOperation(new IrConvert(IrType.U64, X, IrConversion.Trap)), Is.False);
      Assert.That(SaturationTerms.IsOperation(new IrBinary(IrBinaryOp.Divide, X, U(3))), Is.False);
      Assert.That(SaturationTerms.IsOperation(new IrIntrinsic(IrIntrinsicOp.ByteSwap, IrType.U32, [X])), Is.False);
      Assert.That(SaturationTerms.IsLeaf(new IrLocalRef(hue)), Is.False);
      Assert.That(SaturationTerms.InRegion(new IrBinary(IrBinaryOp.Add, X, new IrBinary(IrBinaryOp.Divide, X, U(3)))), Is.False);
      Assert.That(SaturationTerms.Term(new IrBinary(IrBinaryOp.Add, X, new IrBinary(IrBinaryOp.Divide, X, U(3))), []), Is.Null);
      Assert.That(new ENodePricing(Narrow, Objective.Balanced).Of(new IrBinary(IrBinaryOp.Divide, X, U(3))), Is.EqualTo(long.MaxValue));
    });
  }

  [Test]
  public void ALeafIsNoOperation_AndAnOperationIsNoLeaf() {
    var graph = new EGraph();
    var constant = graph.NodesOf(graph.Add(ETerm.Constant(IrType.U32, 7)))[0];
    var sum = graph.NodesOf(graph.Add(ETerm.Binary(IrBinaryOp.Add, ETerm.Constant(IrType.U32, 1), ETerm.Constant(IrType.U32, 2))))[0];
    Assert.Multiple(() => {
      Assert.That(() => SaturationTerms.Expression(constant, []), Throws.ArgumentException);
      Assert.That(() => SaturationTerms.Leaf(sum, []), Throws.ArgumentException);
      Assert.That(SaturationTerms.Leaf(constant, []), Is.EqualTo(new IrConst(IrType.U32, 7)));
      Assert.That(constant.ToString(), Does.Contain("7"));
    });
  }

  [Test]
  public void TheGraph_StopsAtItsNodeAndRoundLimits() {
    IrExpr deep = X;
    for (var level = 0; level < 6; ++level)
      deep = new IrBinary(level % 2 == 0 ? IrBinaryOp.Add : IrBinaryOp.Multiply, deep, new IrBinary(IrBinaryOp.Multiply, X, U(level + 3)));

    EGraph Graph() {
      var graph = new EGraph();
      graph.Add(SaturationTerms.Term(deep, [])!);
      return graph;
    }

    Assert.Multiple(() => {
      Assert.That(Graph().Run(SaturationRewrites.Identities(), 10_000_000, 50, 30), Is.EqualTo(SaturationStop.NodeLimit));
      Assert.That(Graph().Run(SaturationRewrites.Identities(), 10_000_000, 1_000_000, 1), Is.EqualTo(SaturationStop.IterationLimit));
      Assert.That(Graph().Run(SaturationRewrites.Identities(), 10, 1_000_000, 30), Is.EqualTo(SaturationStop.Budget));
      Assert.That(Graph().Run(SaturationRewrites.Identities(algebra: false), 10_000_000, 1_000_000, 30), Is.EqualTo(SaturationStop.Saturated));
    });
  }

  [Test]
  public void AMultiplicationOf64Bits_IsShiftedByTheBitsOfItsFactor() {
    var product = new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(_w), new IrConst(IrType.U64, unchecked((long)0x8000_0000_0000_0000UL)));
    var result = O0602EqualitySaturation.Run(new IrFunction("G", true, IrType.U64, [_w], [], new IrBlock([new IrReturn(product)])), EqualitySaturationTests.Expensive("Multiply", IrType.U64), Objective.Balanced, 1_000_000);
    Assert.That(SaturationForm.Of(((IrReturn)result.Function.Body.Statements[0]).Value!), Is.EqualTo("Shl(w, 63)"));
  }

  /// <summary>The walk: nested blocks by their path, the chosen part of an alternative only, a lambda left alone.</summary>
  [Test]
  public void TheWalk_ReachesNestedBlocksAndTheChosenPartOnly() {
    var product = new IrBinary(IrBinaryOp.Multiply, X, U(15));
    var lambda = new IrLambda(IrType.Function(IrType.U32, IrType.U32), [], [_x], [], new IrBlock([new IrReturn(product)]));
    var function = Function(
      new IrIf(new IrBinary(IrBinaryOp.Equal, X, U(0)), new IrBlock([new IrAssign(_x, product)]), null),
      new IrAlternativeStmt(new IrBlock([new IrAssign(_x, product)]), new IrBlock([new IrAssign(_x, product)])),
      new IrExprStmt(lambda),
      new IrReturn(new IrAlternative(product, product)));
    var result = Run(function);
    var statements = result.Function.Body.Statements;
    Assert.Multiple(() => {
      Assert.That(result.Regions.Select(region => region.Position), Is.EqualTo(new[] { "1.1.1", "2.1", "4" }));
      Assert.That(SaturationForm.Of(((IrAssign)((IrAlternativeStmt)statements[1]).Original.Statements[0]).Value), Is.EqualTo("Mul(x, 15)"));
      Assert.That(((IrExprStmt)statements[2]).Expression, Is.SameAs(lambda));
      Assert.That(statements[3], Is.TypeOf<IrReturn>().And.Property(nameof(IrReturn.Value)).TypeOf<IrAlternative>());
      Assert.That(SaturationForm.Of(((IrAlternative)((IrReturn)statements[3]).Value!).Chosen), Is.EqualTo("Sub(Shl(x, 4), x)"));
    });
  }

  /// <summary>A recognizer sees a deep class through stand-ins, and what it proposes is added in terms of the graph's classes.</summary>
  [Test]
  public void ARecognizer_SeesADeepClassThroughStandInsAndAddsItsForm() {
    IrExpr deep = X;
    for (var level = 0; level < RecognizerRewrite.Depth + 1; ++level)
      deep = new IrBinary(IrBinaryOp.Xor, deep, U(level + 1));
    var cancelled = new IrBinary(IrBinaryOp.Xor, deep, deep);
    var rule = new SelfCancelling();
    var result = Run(Function(new IrReturn(cancelled)), [rule, new Throwing(), new Mistyped()]);
    Assert.Multiple(() => {
      Assert.That(rule.StandIns, Is.GreaterThan(0));
      Assert.That(result.Regions, Has.Count.EqualTo(1));
      Assert.That(result.Regions[0].Proof, Does.Contain("unproven"));
      Assert.That(SaturationForm.Of(((IrReturn)result.Function.Body.Statements[0]).Value!), Is.EqualTo("0"));
    });
  }

  [Test]
  public void ARecognizerRewrite_ChecksItsArguments() {
    var context = new RuleContext(Function(), RuleTarget.Neutral);
    Assert.Multiple(() => {
      Assert.That(() => new RecognizerRewrite(null!, context, [], () => ""), Throws.ArgumentNullException);
      Assert.That(() => new RecognizerRewrite(new SelfCancelling(), null!, [], () => ""), Throws.ArgumentNullException);
      Assert.That(() => new RecognizerRewrite(new SelfCancelling(), context, null!, () => ""), Throws.ArgumentNullException);
      Assert.That(() => new RecognizerRewrite(new SelfCancelling(), context, [], null!), Throws.ArgumentNullException);
    });
  }

  /// <summary>A pattern whose variable or constant appears twice matches only where both sides are the same.</summary>
  [Test]
  public void APatternWithARepeatedName_MatchesTheSameClassOrConstantOnly() {
    var graph = new EGraph();
    var same = graph.Add(ETerm.Binary(IrBinaryOp.Add, ETerm.Constant(IrType.U32, 5), ETerm.Constant(IrType.U32, 5)));
    var different = graph.Add(ETerm.Binary(IrBinaryOp.Add, ETerm.Constant(IrType.U32, 5), ETerm.Constant(IrType.U32, 6)));
    var twice = EPattern.Node(ENodeKind.Binary, (int)IrBinaryOp.Add, EPattern.Var("a"), EPattern.Var("a"));
    var constants = EPattern.Node(ENodeKind.Binary, (int)IrBinaryOp.Add, EPattern.Constant("k"), EPattern.Constant("k"));
    Assert.Multiple(() => {
      Assert.That(EMatcher.At(graph, twice, graph.NodesOf(same)[0]).Count(), Is.EqualTo(1));
      Assert.That(EMatcher.At(graph, twice, graph.NodesOf(different)[0]).Count(), Is.Zero);
      Assert.That(EMatcher.At(graph, constants, graph.NodesOf(same)[0]).Count(), Is.EqualTo(1));
      Assert.That(EMatcher.At(graph, constants, graph.NodesOf(different)[0]).Count(), Is.Zero);
    });
  }

  /// <summary>Recognizes <c>a ^ a</c> as 0, unproven, and counts the stand-ins it was shown.</summary>
  private sealed class SelfCancelling() : IrRule("O0901", "self-cancelling exclusive or") {

    public int StandIns { get; private set; }

    public override bool TryApply(IrExpr expression, RuleContext context, [NotNullWhen(true)] out IrExpr? replacement) {
      this.StandIns += IrTree.Nodes(expression).Count(node => node is IrLocalRef { Local.Name: var name } && name.StartsWith("class", StringComparison.Ordinal));
      replacement = expression is IrBinary { Op: IrBinaryOp.Xor } both && both.Left.Equals(both.Right) ? new IrConst(both.Type, 0) : null;
      return replacement is not null;
    }

  }

  /// <summary>A recognizer that fails: its failure is no candidate.</summary>
  private sealed class Throwing() : IrRule("O0902", "throwing") {

    public override bool TryApply(IrExpr expression, RuleContext context, [NotNullWhen(true)] out IrExpr? replacement)
      => throw new InvalidOperationException("no");

  }

  /// <summary>A recognizer that proposes a value of another type: no candidate either.</summary>
  private sealed class Mistyped() : IrRule("O0903", "mistyped") {

    public override bool TryApply(IrExpr expression, RuleContext context, [NotNullWhen(true)] out IrExpr? replacement) {
      replacement = new IrConst(IrType.U64, 0);
      return true;
    }

  }

}
