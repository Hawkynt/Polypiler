using System;
using Polypiler.Core.Analysis;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

public sealed partial class GoKnownBounds {

  /// <summary>
  /// An expression with a remainder of integers for one of doubles (#4168), where the divisor always is above 0 and no one sees the
  /// sign of a zero: it is converted to an integer, compared with a whole number, or its dividend never is negative.
  /// <see langword="null"/> for any other expression.
  /// </summary>
  private IrExpr? Narrowed(IrExpr expression, ProgramPoint? point) {
    switch (expression) {
      case IrConvert { Contract: IrConversion.Trap, Type: { IsInteger: true, IsBigInt: false } } conversion when this.Remainder(conversion.Operand, point) is { } remainder:
        return conversion.Type == remainder.Type ? remainder : conversion with { Operand = remainder };
      case IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [var word] } when this.Remainder(word, point) is { } remainder:
        return expression.Type == remainder.Type ? remainder : new IrConvert(expression.Type, remainder);
      case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual, Right: IrConst { Type.Kind: IrTypeKind.F64, Value: var bits } } comparison
          when BitConverter.Int64BitsToDouble(bits) is >= int.MinValue and <= int.MaxValue and var number && Math.Truncate(number) == number && this.Remainder(comparison.Left, point) is { } remainder:
        return comparison with { Left = remainder, Right = new IrConst(remainder.Type, (long)number) };
      default:
        return this.Remainder(expression, point) is { } plain && this.Range(plain.Left, point).Min >= 0 ? new IrConvert(IrType.F64, plain) : null;
    }
  }

  private IrBinary? Remainder(IrExpr expression, ProgramPoint? point) => GoIntegerRemainders.Of(expression) is { } remainder && this.IsAbove0(remainder.Right, point) ? remainder : null;

  /// <summary>Whether an integer always is above 0: by its interval, or by what a test in front of the statement says.</summary>
  private bool IsAbove0(IrExpr number, ProgramPoint? point) => this.Range(number, point).Min > 0
    || (point is { } at && this.Wide(number, at) is { } wide
      && this.Known(at, [number], facts => facts.Relations.Decide(new IrBinary(IrBinaryOp.Greater, wide, new IrConst(wide.Type, 0)), at) == Truth.True, false));

}
