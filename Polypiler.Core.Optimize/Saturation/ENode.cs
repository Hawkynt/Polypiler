using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Saturation;

/// <summary>What an e-node is.</summary>
public enum ENodeKind {

  /// <summary>An integer constant; <see cref="ENode.Value"/> is its value.</summary>
  Constant,

  /// <summary>A value the region reads and does not compute, a local; <see cref="ENode.Value"/> is its index among the region's leaves.</summary>
  Leaf,

  /// <summary>An <see cref="IrBinary"/>; <see cref="ENode.Op"/> is its <see cref="IrBinaryOp"/>.</summary>
  Binary,

  /// <summary>An <see cref="IrUnary"/>; <see cref="ENode.Op"/> is its <see cref="IrUnaryOp"/>.</summary>
  Unary,

  /// <summary>A wrapping <see cref="IrConvert"/> between integers.</summary>
  Convert,

  /// <summary>An <see cref="IrIntrinsic"/>; <see cref="ENode.Op"/> is its <see cref="IrIntrinsicOp"/>.</summary>
  Intrinsic,

  /// <summary>Only in an <see cref="ETerm"/>: a class of the graph; <see cref="ETerm.Value"/> is its id.</summary>
  Class

}

/// <summary>
/// An operation over e-classes: its kind, operator and type, a constant or leaf index, and the classes of
/// its operands. Two nodes with the same <see cref="Key"/> are the same node.
/// </summary>
public sealed class ENode {

  /// <summary>Makes a node.</summary>
  public ENode(ENodeKind kind, int op, IrType type, long value, IReadOnlyList<int> kids) {
    this.Kind = kind;
    this.Op = op;
    this.Type = type;
    this.Value = value;
    this.Kids = kids;
    this.Key = string.Create(CultureInfo.InvariantCulture, $"{(int)kind}:{op}:{type}:{value}:{string.Join(',', kids)}");
  }

  /// <summary>What the node is.</summary>
  public ENodeKind Kind { get; }

  /// <summary>The operator, by its enum value.</summary>
  public int Op { get; }

  /// <summary>The type of the value.</summary>
  public IrType Type { get; }

  /// <summary>The value of a constant, the index of a leaf; 0 otherwise.</summary>
  public long Value { get; }

  /// <summary>The classes of the operands, in order.</summary>
  public IReadOnlyList<int> Kids { get; }

  /// <summary>The identity of the node, also its order where two nodes tie.</summary>
  public string Key { get; }

  /// <summary>Whether the node computes nothing: a constant or a leaf.</summary>
  public bool IsLeaf => this.Kind is ENodeKind.Constant or ENodeKind.Leaf;

  /// <summary>The same node over other classes.</summary>
  public ENode With(IReadOnlyList<int> kids) => new(this.Kind, this.Op, this.Type, this.Value, kids);

  /// <summary>The name of the operator as the cost profile spells it: <c>Multiply</c>, <c>RotateLeft</c>, <c>Convert</c>.</summary>
  public string OperatorName => this.Kind switch {
    ENodeKind.Binary => ((IrBinaryOp)this.Op).ToString(),
    ENodeKind.Unary => ((IrUnaryOp)this.Op).ToString(),
    ENodeKind.Intrinsic => ((IrIntrinsicOp)this.Op).ToString(),
    ENodeKind.Convert => "Convert",
    _ => this.Kind.ToString()
  };

  /// <inheritdoc/>
  public override string ToString() => this.Key;

}

/// <summary>A tree over the operators of <see cref="ENode"/> whose leaves may be classes of a graph: what a rewrite proposes.</summary>
/// <param name="Kind">What the node is.</param>
/// <param name="Op">The operator, by its enum value.</param>
/// <param name="Type">The type of the value.</param>
/// <param name="Value">The value of a constant, the index of a leaf, the id of a class.</param>
/// <param name="Kids">The operands.</param>
public sealed record ETerm(ENodeKind Kind, int Op, IrType Type, long Value, IReadOnlyList<ETerm> Kids) {

  /// <summary>A constant, its value wrapped to the type.</summary>
  public static ETerm Constant(IrType type, long value) => new(ENodeKind.Constant, 0, type, IrOperators.Wrap(type, value), []);

  /// <summary>A class of the graph.</summary>
  public static ETerm Of(int cls, IrType type) => new(ENodeKind.Class, 0, type, cls, []);

  /// <summary>A binary operation; its type is that of its left operand.</summary>
  public static ETerm Binary(IrBinaryOp op, ETerm left, ETerm right) => new(ENodeKind.Binary, (int)op, left.Type, 0, [left, right]);

  /// <summary>A unary operation.</summary>
  public static ETerm Unary(IrUnaryOp op, ETerm operand) => new(ENodeKind.Unary, (int)op, operand.Type, 0, [operand]);

  /// <summary>The term as the IR writes it, a shift of <c>u32</c> as <c>(ShiftLeft.u32 a 4:i32)</c>.</summary>
  public override string ToString() => this.Kind switch {
    ENodeKind.Constant => string.Create(CultureInfo.InvariantCulture, $"{this.Value}:{this.Type}"),
    ENodeKind.Leaf => string.Create(CultureInfo.InvariantCulture, $"leaf{this.Value}"),
    ENodeKind.Class => string.Create(CultureInfo.InvariantCulture, $"class{this.Value}"),
    _ => $"({new ENode(this.Kind, this.Op, this.Type, 0, []).OperatorName}.{this.Type} {string.Join(' ', this.Kids.Select(kid => kid.ToString()))})"
  };

}
