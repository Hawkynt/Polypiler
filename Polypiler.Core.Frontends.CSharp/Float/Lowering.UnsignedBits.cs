using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The bits of a floating-point number as an unsigned integer (#3897), <c>BitConverter.SingleToUInt32Bits</c>, and
/// back. The IR has them as signed integers: a conversion that keeps every bit stands between the two.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>A call of one of the four unsigned forms; <see langword="null"/> for any other call.</summary>
  private IrExpr? UnsignedBits(IMethodSymbol method, List<ExpressionSyntax> operands, IrType type) {
    if (method.ContainingType.ToDisplayString() != "System.BitConverter")
      return null;

    return method.Name switch {
      "SingleToUInt32Bits" => Convert(new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I32, [this.Value(operands[0])]), type),
      "DoubleToUInt64Bits" => Convert(new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I64, [this.Value(operands[0])]), type),
      "UInt32BitsToSingle" => new IrIntrinsic(IrIntrinsicOp.BitsFloat, type, [Convert(this.Value(operands[0]), IrType.I32)]),
      "UInt64BitsToDouble" => new IrIntrinsic(IrIntrinsicOp.BitsFloat, type, [Convert(this.Value(operands[0]), IrType.I64)]),
      _ => null
    };
  }

}
