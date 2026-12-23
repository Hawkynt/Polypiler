using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Saturation;

/// <summary>
/// The pure expression regions of O0602 and the way between their IR and the nodes of an e-graph. A
/// region is a maximal expression whose every node is a wrapping integer operation that neither traps
/// nor has an effect - <c>+ - · &amp; | ^</c>, the shifts, negation, complement, a wrapping conversion
/// between integers, a rotate and a population count - and whose leaves are integer constants and
/// locals. Any other node ends the region: a load, a call, a checked or dividing operation is never in
/// one, so that an extracted form may repeat, drop or reorder its leaves without changing what the
/// program does (#2216, ADR 0304).
/// </summary>
public static class SaturationTerms {

  private static readonly HashSet<IrBinaryOp> _binary = [
    IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply, IrBinaryOp.And, IrBinaryOp.Or, IrBinaryOp.Xor,
    IrBinaryOp.ShiftLeft, IrBinaryOp.ShiftRight, IrBinaryOp.ShiftRightLogical
  ];

  private static readonly HashSet<IrIntrinsicOp> _intrinsics = [IrIntrinsicOp.RotateLeft, IrIntrinsicOp.RotateRight, IrIntrinsicOp.PopCount];

  private static bool IsWord(IrType type) => type.IsInteger && !type.IsEnum;

  /// <summary>Whether an expression is an operation a region may hold, whatever its operands.</summary>
  public static bool IsOperation(IrExpr expression) => expression switch {
    IrBinary binary => _binary.Contains(binary.Op) && IsWord(binary.Type) && IsWord(binary.Left.Type) && IsWord(binary.Right.Type) && IrOperators.Accepts(binary.Op, binary.Left.Type, binary.Right.Type),
    IrUnary { Op: IrUnaryOp.Negate or IrUnaryOp.BitNot } unary => IsWord(unary.Type) && IrOperators.Accepts(unary.Op, unary.Operand.Type),
    IrConvert { Contract: IrConversion.Wrap } conversion => IsWord(conversion.Type) && IsWord(conversion.Operand.Type),
    IrIntrinsic intrinsic => _intrinsics.Contains(intrinsic.Op) && IsWord(intrinsic.Type) && intrinsic.Arguments.All(argument => IsWord(argument.Type)),
    _ => false
  };

  /// <summary>Whether an expression is a leaf a region may hold: an integer constant or local.</summary>
  public static bool IsLeaf(IrExpr expression) => expression is IrConst or IrLocalRef && IsWord(expression.Type);

  /// <summary>Whether an expression is an operation of a region, all the way down to its leaves.</summary>
  public static bool InRegion(IrExpr expression)
    => IsOperation(expression) && IrTree.Operands(expression).All(operand => IsLeaf(operand) || InRegion(operand));

  /// <summary>The operation of a node over operands.</summary>
  /// <param name="node">The node, an operation.</param>
  /// <param name="operands">Its operands, in order.</param>
  /// <returns>The expression.</returns>
  public static IrExpr Expression(ENode node, IReadOnlyList<IrExpr> operands) {
    ArgumentNullException.ThrowIfNull(node);
    ArgumentNullException.ThrowIfNull(operands);
    return node.Kind switch {
      ENodeKind.Binary => new IrBinary((IrBinaryOp)node.Op, operands[0], operands[1]),
      ENodeKind.Unary => new IrUnary((IrUnaryOp)node.Op, operands[0]),
      ENodeKind.Convert => new IrConvert(node.Type, operands[0], IrConversion.Wrap),
      ENodeKind.Intrinsic => new IrIntrinsic((IrIntrinsicOp)node.Op, node.Type, operands),
      _ => throw new ArgumentException($"{node} is no operation", nameof(node))
    };
  }

  /// <summary>
  /// An expression of a region as a term: its locals as leaves, numbered in <paramref name="leaves"/>;
  /// <paramref name="classes"/> names the locals that stand for a class of the graph. <see langword="null"/>
  /// where the expression holds anything a region cannot.
  /// </summary>
  public static ETerm? Term(IrExpr expression, List<IrLocal> leaves, IReadOnlyDictionary<IrLocal, int>? classes = null) {
    ArgumentNullException.ThrowIfNull(expression);
    ArgumentNullException.ThrowIfNull(leaves);
    switch (expression) {
      case IrConst constant when IsWord(constant.Type):
        return ETerm.Constant(constant.Type, constant.Value);
      case IrLocalRef reference when IsWord(reference.Type):
        if (classes is not null && classes.TryGetValue(reference.Local, out var cls))
          return ETerm.Of(cls, reference.Type);
        var index = leaves.FindIndex(local => ReferenceEquals(local, reference.Local));
        if (index < 0) {
          index = leaves.Count;
          leaves.Add(reference.Local);
        }

        return new ETerm(ENodeKind.Leaf, 0, reference.Type, index, []);
      case var operation when IsOperation(operation):
        var kids = new List<ETerm>();
        foreach (var operand in IrTree.Operands(operation)) {
          if (Term(operand, leaves, classes) is not { } kid)
            return null;
          kids.Add(kid);
        }

        return operation switch {
          IrBinary binary => new ETerm(ENodeKind.Binary, (int)binary.Op, binary.Type, 0, kids),
          IrUnary unary => new ETerm(ENodeKind.Unary, (int)unary.Op, unary.Type, 0, kids),
          IrConvert conversion => new ETerm(ENodeKind.Convert, 0, conversion.Type, 0, kids),
          IrIntrinsic intrinsic => new ETerm(ENodeKind.Intrinsic, (int)intrinsic.Op, intrinsic.Type, 0, kids),
          _ => null
        };
      default:
        return null;
    }
  }

  /// <summary>The leaf or constant a node stands for, as IR.</summary>
  public static IrExpr Leaf(ENode node, IReadOnlyList<IrLocal> leaves) {
    ArgumentNullException.ThrowIfNull(node);
    ArgumentNullException.ThrowIfNull(leaves);
    return node.Kind switch {
      ENodeKind.Constant => new IrConst(node.Type, node.Value),
      ENodeKind.Leaf => new IrLocalRef(leaves[(int)node.Value]),
      _ => throw new ArgumentException($"{node} is no leaf", nameof(node))
    };
  }

}
