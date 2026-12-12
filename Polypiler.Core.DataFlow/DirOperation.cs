using System;
using Polypiler.Core.IR;

namespace Polypiler.Core.DataFlow;

/// <summary>
/// What an instruction computes. Every operation is one of the tree (ADR 0015): it means exactly the
/// tree operation of the same name, on the instruction's arguments in order, and has no second meaning.
/// </summary>
public abstract record DirOperation;

/// <summary>An operator on two operands, as <see cref="IrBinary"/> computes it.</summary>
/// <param name="Op">The operator.</param>
public sealed record DirBinary(IrBinaryOp Op) : DirOperation {

  /// <summary>Whether the operator compares or combines truth values, so that its result is <c>bool</c> whatever its operands.</summary>
  public bool IsTruthValued => this.Op is IrBinaryOp.Equal or IrBinaryOp.NotEqual or IrBinaryOp.Less or IrBinaryOp.LessOrEqual
    or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual or IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr;

  /// <summary>Whether the right operand is a shift count, which is an <c>i32</c> whatever the left operand.</summary>
  public bool IsShift => this.Op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical;

}

/// <summary>An operator on one operand, as <see cref="IrUnary"/> computes it; the result has the operand's type.</summary>
/// <param name="Op">The operator.</param>
public sealed record DirUnary(IrUnaryOp Op) : DirOperation;

/// <summary>A conversion of the one argument to the instruction's type, as <see cref="IrConvert"/> computes it.</summary>
/// <param name="Mode">What a value outside the target type becomes.</param>
public sealed record DirConvert(IrConversion Mode) : DirOperation;

/// <summary>An intrinsic operation, as <see cref="IrIntrinsic"/> computes it.</summary>
/// <param name="Op">The operation.</param>
public sealed record DirIntrinsic(IrIntrinsicOp Op) : DirOperation;

/// <summary>A call of a function of the same module, as <see cref="IrCall"/> makes it; the arguments are those of the call.</summary>
/// <param name="Callee">The name of the function called.</param>
public sealed record DirCall(string Callee) : DirOperation {

  /// <summary>The name of the function called.</summary>
  public string Callee { get; } = !string.IsNullOrEmpty(Callee) ? Callee : throw new ArgumentException("A call names the function it calls.", nameof(Callee));

}

/// <summary>An element of an array or a view, as <see cref="IrArrayLoad"/> reads it: the arguments are the array and the index.</summary>
public sealed record DirLoadElement : DirOperation {

  /// <summary>The one instance.</summary>
  public static DirLoadElement Instance { get; } = new();

}

/// <summary>A store into an array or a view, as <see cref="IrStore"/> writes it: the arguments are the array, the index and the value; the type is <c>void</c>.</summary>
public sealed record DirStoreElement : DirOperation {

  /// <summary>The one instance.</summary>
  public static DirStoreElement Instance { get; } = new();

}

/// <summary>The number of elements of an array, as <see cref="IrArrayLength"/> reads it: the argument is the array; the result is an <c>i32</c>.</summary>
public sealed record DirArrayLength : DirOperation {

  /// <summary>The one instance.</summary>
  public static DirArrayLength Instance { get; } = new();

}

/// <summary>A new array of the result type, as <see cref="IrNewArray"/> makes it: the argument is the number of elements.</summary>
public sealed record DirNewArray : DirOperation {

  /// <summary>The one instance.</summary>
  public static DirNewArray Instance { get; } = new();

}

/// <summary>An operation of the host, as <see cref="IrHost"/> performs it.</summary>
/// <param name="Op">The operation.</param>
/// <remarks>
/// <see cref="IrHostOp.Open"/> returns a file, whose type is a class of the library; it arrives with the
/// conversions of the tree, which bring the module's declarations (#2208).
/// </remarks>
public sealed record DirHost(IrHostOp Op) : DirOperation;
