using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Passes;

namespace Polypiler.Core.Optimize.Saturation;

/// <summary>
/// A rewrite of the e-graph: offered a node of a class, it proposes terms equal to the node. Each stands
/// for the optimization whose identity it is and carries the class of its proof (ADR 0304).
/// </summary>
/// <param name="Id">The optimization the rewrite stands for, <c>O0125</c>.</param>
/// <param name="Name">What the rewrite does.</param>
/// <param name="ProofClass">How the rewrite is justified.</param>
public abstract class SaturationRewrite(string Id, string Name, string ProofClass) {

  /// <summary>The proof class of a rewrite that is an identity of wrapping arithmetic modulo 2^w, checked exhaustively at 8 and 16 bits by its tests.</summary>
  public const string Identity = "validated-rule";

  /// <summary>The optimization the rewrite stands for.</summary>
  public string Id { get; } = Id;

  /// <summary>What the rewrite does.</summary>
  public string Name { get; } = Name;

  /// <summary>How the rewrite is justified.</summary>
  public string ProofClass { get; } = ProofClass;

  /// <summary>The terms equal to a node.</summary>
  /// <param name="graph">The graph.</param>
  /// <param name="cls">The class of the node.</param>
  /// <param name="node">The node.</param>
  /// <returns>The terms, which may refer to classes of the graph.</returns>
  public abstract IEnumerable<ETerm> Apply(EGraph graph, int cls, ENode node);

  /// <inheritdoc/>
  public override string ToString() => $"{this.Id} {this.Name}";

}

/// <summary>A rewrite given as a pattern and a builder of the term it is equal to; the builder may refuse a match.</summary>
public sealed class PatternRewrite(string id, string name, EPatternNode pattern, Func<EMatch, ENode, ETerm?> build) : SaturationRewrite(id, name, Identity) {

  /// <inheritdoc/>
  public override IEnumerable<ETerm> Apply(EGraph graph, int cls, ENode node) {
    foreach (var match in EMatcher.At(graph, pattern, node))
      if (build(match, node) is { } term)
        yield return term;
  }

}

/// <summary>O0001: an operation whose operands are all constants is the constant the interpreter computes; one that traps stays.</summary>
public sealed class FoldRewrite() : SaturationRewrite("O0001", "constant folding", Identity) {

  /// <inheritdoc/>
  public override IEnumerable<ETerm> Apply(EGraph graph, int cls, ENode node) {
    if (node.IsLeaf || graph.ConstantOf(cls) is not null)
      yield break;

    var operands = new List<IrExpr>(node.Kids.Count);
    foreach (var kid in node.Kids) {
      if (graph.ConstantOf(kid) is not { } constant)
        yield break;
      operands.Add(new IrConst(constant.Type, constant.Value));
    }

    if (IrPassSupport.Evaluate(SaturationTerms.Expression(node, operands)) is { } value)
      yield return ETerm.Constant(value.Type, value.Value);
  }

}

/// <summary>The rewrites of O0602 that are identities of wrapping integer arithmetic.</summary>
public static class SaturationRewrites {

  private static EPattern V(string name) => EPattern.Var(name);

  private static EPattern C(string name) => EPattern.Constant(name);

  private static EPatternNode B(IrBinaryOp op, EPattern left, EPattern right) => EPattern.Node(ENodeKind.Binary, (int)op, left, right);

  private static ETerm Of(EMatch match, string name, IrType type) => ETerm.Of(match.Class(name), type);

  /// <summary>The value of a constant as the bits of its type, unsigned.</summary>
  private static ulong Bits(ENode constant) => constant.Type.Bits >= 64 ? unchecked((ulong)constant.Value) : unchecked((ulong)constant.Value) & ((1UL << constant.Type.Bits) - 1);

  private static bool IsPowerOfTwo(ulong value) => value != 0 && (value & (value - 1)) == 0;

  private static ETerm Shift(IrBinaryOp op, ETerm value, int count) => ETerm.Binary(op, value, ETerm.Constant(IrType.I32, count));

  /// <summary>
  /// The identities: constant folding (O0001), commutativity and associativity of the wrapping
  /// <c>+ · &amp; | ^</c> (O0355), a multiplication by a power of two as a shift and back (O0009, O0125), a
  /// multiplication by <c>2^k ± 1</c> as a shift and an addition or subtraction (O0009), and sums and
  /// differences of multiples of one value as one multiple (O0125).
  /// </summary>
  /// <param name="algebra">Whether commutativity and associativity are among them.</param>
  /// <returns>The rewrites, in the order they are offered a node.</returns>
  public static IReadOnlyList<SaturationRewrite> Identities(bool algebra = true) {
    var rewrites = new List<SaturationRewrite> { new FoldRewrite() };
    if (algebra)
      foreach (var op in new[] { IrBinaryOp.Add, IrBinaryOp.Multiply, IrBinaryOp.And, IrBinaryOp.Or, IrBinaryOp.Xor }) {
        rewrites.Add(new PatternRewrite("O0355", $"{op} commutes", B(op, V("a"), V("b")),
          (match, node) => ETerm.Binary(op, Of(match, "b", node.Type), Of(match, "a", node.Type))));
        rewrites.Add(new PatternRewrite("O0355", $"{op} associates", B(op, B(op, V("a"), V("b")), V("c")),
          (match, node) => ETerm.Binary(op, Of(match, "a", node.Type), ETerm.Binary(op, Of(match, "b", node.Type), Of(match, "c", node.Type)))));
      }

    // The IR shifts only integers of 32 and 64 bits, by the low 5 or 6 bits of the count.
    rewrites.Add(new PatternRewrite("O0125", "a shift left is a multiplication", B(IrBinaryOp.ShiftLeft, V("x"), C("k")), (match, node) => {
      var count = match.Constant("k").Value & (node.Type.Bits - 1);
      return ETerm.Binary(IrBinaryOp.Multiply, Of(match, "x", node.Type), ETerm.Constant(node.Type, unchecked((long)(1UL << (int)count))));
    }));
    rewrites.Add(new PatternRewrite("O0009", "a multiplication by a power of two is a shift", B(IrBinaryOp.Multiply, V("x"), C("p")), (match, node) => {
      if (!node.Type.IsWideInteger)
        return null;

      var factor = Bits(match.Constant("p"));
      return IsPowerOfTwo(factor) ? Shift(IrBinaryOp.ShiftLeft, Of(match, "x", node.Type), BitOperations.TrailingZeroCount(factor)) : null;
    }));
    rewrites.Add(new PatternRewrite("O0009", "a multiplication by 2^k - 1 is a shift less the value", B(IrBinaryOp.Multiply, V("x"), C("p")), (match, node) => {
      if (!node.Type.IsWideInteger)
        return null;

      var factor = Bits(match.Constant("p"));
      var above = factor + 1;
      return factor > 1 && IsPowerOfTwo(above) && BitOperations.TrailingZeroCount(above) < node.Type.Bits
        ? ETerm.Binary(IrBinaryOp.Subtract, Shift(IrBinaryOp.ShiftLeft, Of(match, "x", node.Type), BitOperations.TrailingZeroCount(above)), Of(match, "x", node.Type))
        : null;
    }));
    rewrites.Add(new PatternRewrite("O0009", "a multiplication by 2^k + 1 is a shift plus the value", B(IrBinaryOp.Multiply, V("x"), C("p")), (match, node) => {
      if (!node.Type.IsWideInteger)
        return null;

      var factor = Bits(match.Constant("p"));
      return factor > 2 && IsPowerOfTwo(factor - 1)
        ? ETerm.Binary(IrBinaryOp.Add, Shift(IrBinaryOp.ShiftLeft, Of(match, "x", node.Type), BitOperations.TrailingZeroCount(factor - 1)), Of(match, "x", node.Type))
        : null;
    }));
    rewrites.Add(new PatternRewrite("O0125", "a sum of multiples is one multiple", B(IrBinaryOp.Add, B(IrBinaryOp.Multiply, V("x"), C("a")), B(IrBinaryOp.Multiply, V("x"), C("b"))),
      (match, node) => ETerm.Binary(IrBinaryOp.Multiply, Of(match, "x", node.Type), ETerm.Constant(node.Type, unchecked(match.Constant("a").Value + match.Constant("b").Value)))));
    rewrites.Add(new PatternRewrite("O0125", "a difference of multiples is one multiple", B(IrBinaryOp.Subtract, B(IrBinaryOp.Multiply, V("x"), C("a")), B(IrBinaryOp.Multiply, V("x"), C("b"))),
      (match, node) => ETerm.Binary(IrBinaryOp.Multiply, Of(match, "x", node.Type), ETerm.Constant(node.Type, unchecked(match.Constant("a").Value - match.Constant("b").Value)))));
    rewrites.Add(new PatternRewrite("O0125", "a value plus a multiple of it is one multiple", B(IrBinaryOp.Add, V("x"), B(IrBinaryOp.Multiply, V("x"), C("a"))),
      (match, node) => ETerm.Binary(IrBinaryOp.Multiply, Of(match, "x", node.Type), ETerm.Constant(node.Type, unchecked(match.Constant("a").Value + 1)))));
    rewrites.Add(new PatternRewrite("O0125", "a multiple less the value is one multiple", B(IrBinaryOp.Subtract, B(IrBinaryOp.Multiply, V("x"), C("a")), V("x")),
      (match, node) => ETerm.Binary(IrBinaryOp.Multiply, Of(match, "x", node.Type), ETerm.Constant(node.Type, unchecked(match.Constant("a").Value - 1)))));
    rewrites.Add(new PatternRewrite("O0125", "a value plus itself is twice it", B(IrBinaryOp.Add, V("x"), V("x")),
      (match, node) => ETerm.Binary(IrBinaryOp.Multiply, Of(match, "x", node.Type), ETerm.Constant(node.Type, 2))));
    rewrites.Add(new PatternRewrite("O0001", "a multiplication by one is the value", B(IrBinaryOp.Multiply, V("x"), C("p")),
      (match, node) => Bits(match.Constant("p")) == 1 ? Of(match, "x", node.Type) : null));
    rewrites.Add(new PatternRewrite("O0001", "a multiplication by zero is zero", B(IrBinaryOp.Multiply, V("x"), C("p")),
      (match, node) => Bits(match.Constant("p")) == 0 ? ETerm.Constant(node.Type, 0) : null));
    return rewrites;
  }

}
