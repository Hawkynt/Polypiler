using System.Globalization;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Recognize.Rules;

/// <summary>
/// O0627: <c>x % d == c</c> of a constant <c>d</c> becomes one wrapping multiplication and one unsigned comparison, where the
/// target says that is cheaper than a remainder (<see cref="RuleTarget.DivisibilityByProduct"/>).
/// <para>
/// With <c>o'</c> the inverse of an odd <c>o</c> modulo <c>2^32</c>, the product <c>y · o'</c> is the quotient of <c>y</c> where
/// <c>o</c> divides it, and larger than every such quotient where it does not (Granlund and Montgomery 1994, section 9; Warren,
/// <i>Hacker's Delight</i>, 10-17). An unsigned <c>x</c> gives <c>y = x - c</c>, tested <c>≤ ⌊(2^32 - 1 - c) / o⌋</c>, which an
/// <c>x</c> below <c>c</c> exceeds. A signed one is tested for 0 alone: <c>x · o' + a ≤ 2a</c> with <c>a = ⌊(2^31 - 1) / o⌋</c>,
/// read as unsigned. For <c>d = o · 2^k</c> the low <c>k</c> bits are tested by a mask before it, for a variable compared with 0.
/// </para>
/// <para>
/// That <c>o · o' = 1</c> modulo <c>2^w</c> is computed in exact integers and is the certificate (<c>validated-rule</c>): the
/// tests validate the rule on every value at 16 bits, while a solver run on a 32-bit remainder does not finish within the budget.
/// A power of two is left alone, as a mask does it, and so is a divisor of 0, 1 or below 0.
/// </para>
/// </summary>
public sealed class O0627DivisibilityByInverse : ExpressionRule {

  /// <summary>Creates the rule.</summary>
  public O0627DivisibilityByInverse() : base("O0627", "divisibility by a constant with one multiplication") { }

  /// <inheritdoc/>
  protected override IrExpr? Recognize(IrExpr expression, RuleContext context) {
    if (!context.Target.DivisibilityByProduct
        || expression is not IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual, Left: IrBinary { Op: IrBinaryOp.Remainder } remainder } comparison
        || !Images.IsConstant(remainder.Right, out var divisor) || !Images.IsConstant(comparison.Right, out var rest))
      return null;

    var type = remainder.Type;
    // Two registers of a wider type cost more than the one remainder, and a narrower one is computed as 32 bits already.
    if (type.Bits != 32 || !type.IsInteger || divisor < 3 || BitOperations.IsPow2(divisor))
      return null;

    if (rest < 0 || rest >= divisor || type.IsSigned && rest != 0) {
      context.Refuse(this.Id, "compared with a value other than a remainder of the divisor");
      return null;
    }

    var shift = BitOperations.TrailingZeroCount(divisor);
    // The factor of two is tested by a mask, which reads the value again; a value that is computed would be computed twice.
    if (shift > 0 && (rest != 0 || remainder.Left is not IrLocalRef)) {
      context.Refuse(this.Id, "even divisor of a computed value");
      return null;
    }

    var odd = (uint)(divisor >> shift);
    var inverse = Inverse(odd);
    var word = Images.Unsigned(32);
    var value = remainder.Left;
    if (rest != 0)
      value = new IrBinary(IrBinaryOp.Subtract, value, Images.Constant(type, rest));

    var product = new IrBinary(IrBinaryOp.Multiply, value, Images.Constant(type, inverse));
    long bound = (uint.MaxValue - rest) / odd;
    if (type.IsSigned) {
      var offset = int.MaxValue / odd;
      bound = 2L * offset;
      product = new IrBinary(IrBinaryOp.Add, product, Images.Constant(type, offset));
    }

    var divides = comparison.Op == IrBinaryOp.Equal;
    IrExpr after = new IrBinary(divides ? IrBinaryOp.LessOrEqual : IrBinaryOp.Greater, Images.Fit(product, word), Images.Constant(word, bound));
    if (shift > 0) {
      var low = new IrBinary(comparison.Op, new IrBinary(IrBinaryOp.And, remainder.Left, Images.Constant(type, (1L << shift) - 1)), Images.Constant(type, 0));
      after = new IrBinary(divides ? IrBinaryOp.LogicalAnd : IrBinaryOp.LogicalOr, low, after);
    }

    return context.Certify(this.Id, after, string.Create(CultureInfo.InvariantCulture, $"{type} % {divisor} from the inverse {inverse} of {odd} modulo 2^32"), "validated-rule");
  }

  /// <summary>The inverse of an odd number modulo 2^32: each step of Newton's iteration doubles the correct low bits, of which an odd number is its own first three.</summary>
  /// <param name="odd">The number.</param>
  /// <returns>The inverse.</returns>
  public static uint Inverse(uint odd) {
    var inverse = odd;
    for (var bits = 3; bits < 32; bits *= 2)
      inverse *= unchecked(2 - odd * inverse);

    return inverse;
  }

}
