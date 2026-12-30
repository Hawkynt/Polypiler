using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0008 that leaves out the clamps around the conversion of a floating-point number to an integer
/// (#3670): <c>(byte)Math.Clamp(x, 0, 255)</c>, <c>Math.Clamp((int)x, 0, 255)</c> and
/// <c>(byte)(Math.Clamp(x, 0, 1) * 255 + 0.5)</c> are a conversion to <c>uint8</c> that saturates.
/// </summary>
/// <remarks>
/// Every step from the number to the result keeps the order of numbers, rounding included, so a clamp in front of
/// a step is the clamp to the bounds the step gives behind it. All clamps together are one, behind the last step.
/// Where its bounds are the smallest and the largest value of an integer type, the saturating conversion to that type
/// is the same number; a NaN gives 0 both ways, as 0 lies between the bounds.
/// </remarks>
public static class GoSaturatedClamps {

  private static readonly IrType[] _integers = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];

  /// <summary>The module with one conversion in the place of each such clamp.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module)
    => LibraryLegalization.Lower(module, () => throw new UnreachableException("The rewrite calls no function of a library."), (expression, _) => Saturated(expression));

  /// <summary>An integer as a saturating conversion; <see langword="null"/> where it is none, or that would not be shorter.</summary>
  private static IrExpr? Saturated(IrExpr expression) {
    if (expression is not (IrConvert or IrIntrinsic) || Integer(expression) is not { } clamped)
      return null;

    if (_integers.FirstOrDefault(type => IrOperators.Minimum(type) == clamped.Low && IrOperators.Maximum(type) == clamped.High) is not { } limits)
      return null;

    var saturated = new IrConvert(limits, clamped.Number, IrConversion.Saturate);
    if (expression.Type != limits)
      saturated = new IrConvert(expression.Type, saturated);

    return IrTree.Nodes(saturated).Count() < IrTree.Nodes(expression).Count() ? saturated : null;
  }

  /// <summary>
  /// An integer as a floating-point number, truncated and clamped to two bounds; <see langword="null"/> where it is
  /// made another way, or may trap.
  /// </summary>
  private static (IrExpr Number, Int128 Low, Int128 High)? Integer(IrExpr expression) {
    switch (expression) {
      case IrConvert { Type.IsInteger: true, Contract: IrConversion.Saturate, Operand: { Type.IsFloat: true } operand }: {
        var (number, low, high) = Number(operand);
        return (number, Truncated(expression.Type, low), Truncated(expression.Type, high));
      }
      case IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [var operand] }: {
        // Modulo 2^32: the same number only where every one fits.
        var (number, low, high) = Number(operand);
        return Math.Truncate(low) >= (double)IrOperators.Minimum(expression.Type) && Math.Truncate(high) <= (double)IrOperators.Maximum(expression.Type)
          ? (number, Truncated(expression.Type, low), Truncated(expression.Type, high))
          : null;
      }
      case IrConvert { Type.IsInteger: true, Operand: { Type.IsInteger: true } operand } when Integer(operand) is { } inner:
        return inner.Low >= IrOperators.Minimum(expression.Type) && inner.High <= IrOperators.Maximum(expression.Type) ? inner : null;
      case IrIntrinsic { Type.IsInteger: true } intrinsic when Bounded(intrinsic) is var (value, least, most) && Integer(value) is { } inner: {
        Int128 Bound(IrConst? constant, Int128 otherwise) => constant is null ? otherwise : IrOperators.Number(constant.Type, constant.Value);
        var (low, high) = (Bound(least, Int128.MinValue), Bound(most, Int128.MaxValue));
        return low <= high ? (inner.Number, Int128.Clamp(inner.Low, low, high), Int128.Clamp(inner.High, low, high)) : null;
      }
      default:
        return null;
    }
  }

  /// <summary>A floating-point number without the clamps in it, and the bounds they give it.</summary>
  private static (IrExpr Number, double Low, double High) Number(IrExpr expression) {
    switch (expression) {
      case IrIntrinsic intrinsic when Bounded(intrinsic) is var (value, least, most): {
        var (low, high) = (least is null ? double.NegativeInfinity : Value(least), most is null ? double.PositiveInfinity : Value(most));
        // Crossed bounds trap, a NaN is ignored by one operation and the result of another.
        if (!(low <= high))
          break;

        var inner = Number(value);
        return (inner.Number, Math.Clamp(inner.Low, low, high), Math.Clamp(inner.High, low, high));
      }
      case IrIntrinsic { Op: IrIntrinsicOp.Floor, Arguments: [var value] }:
        return Step(value, Math.Floor);
      case IrIntrinsic { Op: IrIntrinsicOp.Ceiling, Arguments: [var value] }:
        return Step(value, Math.Ceiling);
      case IrIntrinsic { Op: IrIntrinsicOp.Truncate, Arguments: [var value] }:
        return Step(value, Math.Truncate);
      case IrIntrinsic { Op: IrIntrinsicOp.RoundEven, Arguments: [var value] }:
        return Step(value, bound => Math.Round(bound, MidpointRounding.ToEven));
      case IrIntrinsic { Op: IrIntrinsicOp.RoundAway, Arguments: [var value] }:
        return Step(value, bound => Math.Round(bound, MidpointRounding.AwayFromZero));
      case IrIntrinsic { Op: IrIntrinsicOp.RoundHalfUp, Arguments: [var value] }:
        return Step(value, IrOperators.RoundHalfUp);
      case IrConvert { Operand: { Type.IsFloat: true } value }:
        return Step(value, bound => bound);
      case IrBinary { Op: IrBinaryOp.Add, Left: IrConst constant } sum when double.IsFinite(Value(constant)):
        return Step(sum.Right, bound => Value(constant) + bound);
      case IrBinary { Op: IrBinaryOp.Add, Right: IrConst constant } sum when double.IsFinite(Value(constant)):
        return Step(sum.Left, bound => bound + Value(constant));
      case IrBinary { Op: IrBinaryOp.Subtract, Right: IrConst constant } difference when double.IsFinite(Value(constant)):
        return Step(difference.Left, bound => bound - Value(constant));
      case IrBinary { Op: IrBinaryOp.Multiply, Left: IrConst constant } product when IsFactor(constant):
        return Step(product.Right, bound => Value(constant) * bound);
      case IrBinary { Op: IrBinaryOp.Multiply, Right: IrConst constant } product when IsFactor(constant):
        return Step(product.Left, bound => bound * Value(constant));
      case IrBinary { Op: IrBinaryOp.Divide, Right: IrConst constant } quotient when IsFactor(constant):
        return Step(quotient.Left, bound => bound / Value(constant));
    }

    return (expression, double.NegativeInfinity, double.PositiveInfinity);

    // The step on the number itself; its bounds are rounded to the type of the step, as its result is.
    (IrExpr, double, double) Step(IrExpr value, Func<double, double> step) {
      var (number, low, high) = Number(value);
      double Rounded(double bound) => IrOperators.Float(expression.Type, IrOperators.Bits(expression.Type, step(bound)));
      return ReferenceEquals(number, value)
        ? (expression, Rounded(low), Rounded(high))
        : (IrTree.With(expression, [.. IrTree.Operands(expression).Select(operand => ReferenceEquals(operand, value) ? number : operand)]), Rounded(low), Rounded(high));
    }
  }

  /// <summary>The operand and the constant bounds of a clamp, a minimum or a maximum; <see langword="null"/> for any other operation.</summary>
  private static (IrExpr Value, IrConst? Low, IrConst? High)? Bounded(IrIntrinsic intrinsic) => intrinsic switch {
    { Op: IrIntrinsicOp.Clamp, Arguments: [var value, IrConst low, IrConst high] } => (value, low, high),
    { Op: IrIntrinsicOp.Min, Arguments: [var value, IrConst high] } => (value, null, high),
    { Op: IrIntrinsicOp.Min, Arguments: [IrConst high, var value] } => (value, null, high),
    { Op: IrIntrinsicOp.Max, Arguments: [var value, IrConst low] } => (value, low, null),
    { Op: IrIntrinsicOp.Max, Arguments: [IrConst low, var value] } => (value, low, null),
    _ => null
  };

  private static double Value(IrConst constant) => IrOperators.Float(constant.Type, constant.Value);

  /// <summary>Whether a product or a quotient by a constant keeps the order, and an infinity one.</summary>
  private static bool IsFactor(IrConst constant) => Value(constant) is > 0 and < double.PositiveInfinity;

  /// <summary>A bound without its fraction, the nearest value of an integer type.</summary>
  private static Int128 Truncated(IrType type, double bound)
    => bound <= (double)IrOperators.Minimum(type) ? IrOperators.Minimum(type) : bound >= (double)IrOperators.Maximum(type) ? IrOperators.Maximum(type) : (Int128)bound;

}
