using System;
using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Loops;

/// <summary>The numbers that are known where a program is written, whichever of the integer and the floating-point types a frontend gave them.</summary>
public static class ConstantNumbers {

  private static readonly Dictionary<string, double> _none = [];

  /// <summary>The number a tree of numbers and constants is, as the module computes it; <see langword="null"/> for any other expression.</summary>
  /// <param name="expression">The expression.</param>
  public static double? Of(IrExpr expression) => Of(expression, _none);

  /// <summary>The number a tree of numbers, constants and globals nothing writes is, as the module computes it; <see langword="null"/> for any other expression.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="constants">The numbers of the globals nothing writes, by name.</param>
  public static double? Of(IrExpr expression, IReadOnlyDictionary<string, double> constants) => expression switch {
    IrConst { Type.Kind: IrTypeKind.F64 } constant => BitConverter.Int64BitsToDouble(constant.Value),
    IrConst { Type: { IsInteger: true, Bits: <= 32 } } constant => constant.Value,
    IrConstRef { Constant: { Type: { Kind: IrTypeKind.F64 }, Values: [var bits] } } => BitConverter.Int64BitsToDouble(bits),
    IrConstRef { Constant: { Type: { IsInteger: true, Bits: <= 32 }, Values: [var whole] } } => whole,
    IrGlobalRef { Global.Name: var name } => constants.TryGetValue(name, out var number) ? number : null,
    IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type: { IsInteger: true, Bits: <= 32 } } operand } => Of(operand, constants),
    IrIntrinsic { Op: IrIntrinsicOp.Floor, Type.Kind: IrTypeKind.F64, Arguments: [var argument] } => Of(argument, constants) is { } floored ? Math.Floor(floored) : null,
    IrIntrinsic { Op: IrIntrinsicOp.Truncate, Type.Kind: IrTypeKind.F64, Arguments: [var argument] } => Of(argument, constants) is { } cut ? Math.Truncate(cut) : null,
    IrBinary { Type.Kind: IrTypeKind.F64 } binary when Of(binary.Left, constants) is { } left && Of(binary.Right, constants) is { } right => binary.Op switch {
      IrBinaryOp.Add => left + right,
      IrBinaryOp.Subtract => left - right,
      IrBinaryOp.Multiply => left * right,
      IrBinaryOp.Divide => left / right,
      IrBinaryOp.Remainder => left % right,
      _ => null
    },
    _ => null
  };

}
