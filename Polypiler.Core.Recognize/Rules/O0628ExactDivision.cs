using System.Globalization;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Recognize.Rules;

/// <summary>
/// Divides by a constant <c>o · 2^k</c> with a shift by <c>k</c> and a wrapping multiplication by the inverse of
/// <c>o</c> modulo two to the width, where the flow of the function proves that nothing remains (#4628). The product
/// of a multiple <c>q · o</c> with that inverse is <c>q</c>; of any other number it is unrelated to the quotient.
/// </summary>
/// <remarks>Granlund and Montgomery, "Division by Invariant Integers using Multiplication" (PLDI 1994), section 9.</remarks>
public sealed class O0628ExactDivision : ExpressionRule {

  /// <summary>Creates the rule.</summary>
  public O0628ExactDivision() : base("O0628", "division without a remainder from a multiplication by the inverse") { }

  /// <inheritdoc/>
  protected override IrExpr? Recognize(IrExpr expression, RuleContext context) {
    if (expression is not IrBinary { Op: IrBinaryOp.Divide, Right: IrConst constant } division || division.Type.IsEnum || constant.Type != division.Type
      || !division.Type.IsInteger || division.Type.Bits < 32 || division.Type.Bits > context.Target.ExactDivisionBits)
      return null;

    var (type, divisor) = (division.Type, (BigInteger)IrOperators.Number(constant.Type, constant.Value));
    var magnitude = BigInteger.Abs(divisor);
    if (magnitude <= BigInteger.One)
      return null;

    if (!type.IsSigned) {
      context.Refuse(this.Id, RefusalReason.Profitability, "the reciprocal of an unsigned division is as cheap");
      return null;
    }

    if (context.Flow is not { } flow || !flow.IsMultiple(division.Left, magnitude) && !flow.IsMultiple(Spelled(division.Left, context, 3), magnitude)) {
      context.Refuse(this.Id, RefusalReason.Bounds, $"the dividend is not known to be a multiple of {magnitude.ToString(CultureInfo.InvariantCulture)}");
      return null;
    }

    var shift = 0;
    var odd = divisor;
    for (; odd.IsEven; odd /= 2)
      ++shift;

    var shifted = shift == 0 ? division.Left : new IrBinary(IrBinaryOp.ShiftRight, division.Left, new IrConst(IrType.I32, shift));
    var result = odd.IsOne ? shifted : odd == BigInteger.MinusOne
      ? new IrBinary(IrBinaryOp.Subtract, new IrConst(type, 0), shifted)
      : new IrBinary(IrBinaryOp.Multiply, shifted, new IrConst(type, Inverse(odd, type.Bits)));
    var description = $"a multiple of {magnitude.ToString(CultureInfo.InvariantCulture)} divided";
    return context.Certify(this.Id, result, description, "validated-rule");
  }

  /// <summary>
  /// A value with its variables of one value written out, a few levels deep: of a variable that may be negative the
  /// congruences know only what a power of two divides, and its definition says more.
  /// </summary>
  private static IrExpr Spelled(IrExpr value, RuleContext context, int levels) => value switch {
    IrLocalRef reference when levels > 0 && context.Definition(reference.Local) is { } definition => Spelled(definition, context, levels - 1),
    IrBinary binary => new IrBinary(binary.Op, Spelled(binary.Left, context, levels), Spelled(binary.Right, context, levels)),
    _ => value
  };

  /// <summary>The number whose product with an odd one is 1 modulo two to the width, read with its sign.</summary>
  private static long Inverse(BigInteger odd, int bits) {
    var modulus = BigInteger.One << bits;
    var unsigned = ((odd % modulus) + modulus) % modulus;
    // Each step of Newton's iteration doubles the correct low bits; an odd number is its own inverse modulo 8.
    var inverse = unsigned;
    for (var correct = 3; correct < bits; correct *= 2)
      inverse = ((inverse * (2 - unsigned * inverse)) % modulus + modulus) % modulus;

    return (long)(inverse >= modulus >> 1 ? inverse - modulus : inverse);
  }

}
