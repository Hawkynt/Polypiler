using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Computations wrapped to an integer type, on the type that needs the fewest conversions (#3106).
  private sealed partial class Writer {

    /// <summary>
    /// A wrapping conversion between integers with the fewest conversions in it. The low bits of a sum,
    /// a difference, a product, a bitwise operation and a shift to the left depend on the low bits of the
    /// operands alone, so <c>uint8(uint32(a) + uint32(b))</c> is <c>a + b</c>, and
    /// <c>uint8((int32(a) ^ int32(b)) &amp; 255)</c> is <c>uint8(a ^ b)</c>.
    /// </summary>
    /// <param name="conversion">A conversion to an integer type no wider than that of its operand.</param>
    /// <returns>The computation on the type itself, or on the unsigned one of the width it has with the conversion around it; the conversion where neither saves one.</returns>
    private IrExpr Fewest(IrConvert conversion) {
      var to = conversion.Type;
      var operand = Unmasked(conversion.Operand, to);
      IrExpr best = conversion with { Operand = operand };
      var direct = LowBits(operand, to);
      if (Conversions(direct) < Conversions(best))
        best = direct;

      var unsigned = new IrConvert(to, LowBits(operand, operand.Type.Bits switch { 64 => IrType.U64, 32 => IrType.U32, 16 => IrType.U16, _ => IrType.U8 }));
      if (Conversions(unsigned) < Conversions(best))
        best = unsigned;

      // The conversion that is left may be one from further inside, with a computation of its own in it. Each time there are fewer.
      return best is IrConvert { Contract: IrConversion.Wrap, Operand: { Type.IsInteger: true } inner } left && !ReferenceEquals(inner, operand) && to.Bits <= inner.Type.Bits ? this.Fewest(left) : best;
    }

    /// <summary>An expression of a type with the low bits of a value that is no narrower. A checked operation that always fits (#3920) is the one that wraps.</summary>
    private IrExpr LowBits(IrExpr value, IrType type) {
      value = Unmasked(value, type);
      if (value.Type == type)
        return value;

      if (this._fitting.ContainsKey(value))
        value = value switch {
          IrConvert checkedConversion => checkedConversion with { Contract = IrConversion.Wrap },
          IrBinary { Op: IrBinaryOp.AddChecked } sum => sum with { Op = IrBinaryOp.Add },
          IrBinary { Op: IrBinaryOp.SubtractChecked } difference => difference with { Op = IrBinaryOp.Subtract },
          IrBinary { Op: IrBinaryOp.MultiplyChecked } product => product with { Op = IrBinaryOp.Multiply },
          _ => value
        };

      var sameWidth = value.Type.Bits == type.Bits;
      switch (value) {
        // A constant that is another number on a narrower type - 300 is 44 on a byte - is written as it is.
        case IrConst constant when sameWidth || IrOperators.Number(constant.Type, constant.Value) is var number && number >= IrOperators.Minimum(type) && number <= IrOperators.Maximum(type):
          return new IrConst(type, IrOperators.Wrap(type, constant.Value));
        case IrConvert { Contract: IrConversion.Wrap, Operand: { Type.IsInteger: true } operand }:
          return operand.Type.Bits >= type.Bits ? LowBits(operand, type) : new IrConvert(type, operand);
        case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor } binary:
          return new IrBinary(binary.Op, LowBits(binary.Left, type), LowBits(binary.Right, type));
        // The width of the value masks the count.
        case IrBinary { Op: IrBinaryOp.ShiftLeft } shift when sameWidth:
          return new IrBinary(shift.Op, LowBits(shift.Left, type), shift.Right);
        case IrBinary { Op: IrBinaryOp.ShiftRightLogical } shift when sameWidth && !type.IsSigned:
          return new IrBinary(shift.Op, LowBits(shift.Left, type), shift.Right);
        case IrUnary { Op: IrUnaryOp.BitNot } complement:
          return new IrUnary(IrUnaryOp.BitNot, LowBits(complement.Operand, type));
        default:
          return new IrConvert(type, value);
      }
    }

    /// <summary>A value without the masks that keep every bit of a type: <c>x &amp; 255</c> of which only a byte is wanted.</summary>
    private static IrExpr Unmasked(IrExpr value, IrType type) {
      while (value is IrBinary { Op: IrBinaryOp.And, Right: IrConst mask } masked && IrOperators.Wrap(type, mask.Value) == IrOperators.Wrap(type, -1))
        value = masked.Left;

      return value;
    }

    /// <summary>
    /// The conversions Go needs for an expression; a logical shift of a signed value goes through the
    /// unsigned type and back, and a constant that changes counts more than any computation has.
    /// </summary>
    private static int Conversions(IrExpr expression) => IrTree.Nodes(expression).Sum(node => node switch {
      IrConvert { Operand: IrConst } => 1 << 16,
      IrConvert { Type: { IsNumeric: true } to, Operand.Type: { IsNumeric: true } from } => GoHelpers.GoName(to) == GoHelpers.GoName(from) ? 0 : 1,
      IrConvert => 1,
      IrBinary { Op: IrBinaryOp.ShiftRightLogical, Type.IsSigned: true } => 2,
      _ => 0
    });

  }

}
