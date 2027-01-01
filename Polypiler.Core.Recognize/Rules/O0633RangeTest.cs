using System;
using System.Globalization;
using Polypiler.Core.IR;

namespace Polypiler.Core.Recognize.Rules;

/// <summary>
/// O0633: a value tested against two constant bounds, <c>lo &lt;= x &amp;&amp; x &lt;= hi</c>, becomes one unsigned comparison,
/// <c>(uint)x - lo &lt;= hi - lo</c>, and the complement <c>x &lt; lo || x &gt; hi</c> the same with <c>&gt;</c>, where the target says
/// that is cheaper (<see cref="RuleTarget.RangeByOneComparison"/>).
/// <para>
/// Below <c>lo</c> the difference wraps to the values above <c>hi - lo</c>. Both comparisons read the same value, which has no
/// effect and cannot trap, so that computing it once is the same; either bound may stand on either side and be strict. Bounds
/// that are not constants are in no known order and stay, as do constant ones in the wrong order, which no value lies between.
/// The replacement needs the host's proof of the expression.
/// </para>
/// </summary>
public sealed class O0633RangeTest : ExpressionRule {

  /// <summary>Creates the rule.</summary>
  public O0633RangeTest() : base("O0633", "range test with one comparison") { }

  /// <inheritdoc/>
  protected override IrExpr? Recognize(IrExpr expression, RuleContext context) {
    if (!context.Target.RangeByOneComparison || expression is not IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } pair
        || pair.Left is not IrBinary first || pair.Right is not IrBinary second)
      return null;

    // The complement is a pair of the tests the inside fails.
    var inside = pair.Op == IrBinaryOp.LogicalAnd;
    if (Bound(first, inside) is not { } one || Bound(second, inside) is not { } other || one.IsLower == other.IsLower || !IrShape.Same(one.Value, other.Value))
      return null;

    var type = one.Value.Type;
    if (type.Bits > 32)
      return null;

    if (one.Limit is null || other.Limit is null) {
      context.Refuse(this.Id, "a bound is no constant");
      return null;
    }

    var (low, high) = one.IsLower ? (one.Limit.Value, other.Limit.Value) : (other.Limit.Value, one.Limit.Value);
    if (low > high) {
      context.Refuse(this.Id, "the bounds are in the wrong order");
      return null;
    }

    // A bound no value of the type is beyond leaves one comparison already.
    if (low <= IrOperators.Minimum(type) || high >= IrOperators.Maximum(type))
      return null;

    if (!IrShape.IsTrapFree(one.Value)) {
      context.Refuse(this.Id, "operand may trap or have effects");
      return null;
    }

    // In the 32-bit type of the value's own sign, so that no conversion stands between the value and the difference.
    var (word, computed) = (Images.Unsigned(32), type.IsSigned || type.Bits < 32 ? IrType.I32 : IrType.U32);
    var distance = Images.Fit(one.Value, computed);
    if (low != 0)
      distance = new IrBinary(IrBinaryOp.Subtract, distance, Images.Constant(computed, (long)low));

    var after = new IrBinary(inside ? IrBinaryOp.LessOrEqual : IrBinaryOp.Greater, Images.Fit(distance, word), Images.Constant(word, (long)(high - low)));
    return context.Confirm(this.Id, expression, after, string.Create(CultureInfo.InvariantCulture, $"{type} between {low} and {high}"));
  }

  /// <summary>
  /// A comparison as a bound of a value: for the inside <c>x &gt;= limit</c> or <c>x &lt;= limit</c>, for the outside its negation.
  /// The limit is <see langword="null"/> where neither side is a constant; <see langword="null"/> for any other comparison.
  /// </summary>
  private static (IrExpr Value, bool IsLower, Int128? Limit)? Bound(IrBinary comparison, bool inside) {
    if (comparison.Op is not (IrBinaryOp.Less or IrBinaryOp.LessOrEqual or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual) || !comparison.Left.Type.IsInteger || comparison.Left.Type.IsBigInt)
      return null;

    var (value, op, bound) = comparison.Left is IrConst && comparison.Right is not IrConst
      ? (comparison.Right, Images.Mirror(comparison.Op), comparison.Left)
      : (comparison.Left, comparison.Op, comparison.Right);
    // Outside, x < lo is the failure of x >= lo.
    if (!inside)
      op = op switch {
        IrBinaryOp.Less => IrBinaryOp.GreaterOrEqual,
        IrBinaryOp.LessOrEqual => IrBinaryOp.Greater,
        IrBinaryOp.Greater => IrBinaryOp.LessOrEqual,
        _ => IrBinaryOp.Less
      };

    var lower = op is IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual;
    if (!Images.IsConstant(bound, out var given))
      return (value, lower, null);

    Int128 limit = value.Type.IsSigned || given >= 0 ? given : (Int128)given + (Int128.One << value.Type.Bits);
    return (value, lower, op switch { IrBinaryOp.Greater => limit + 1, IrBinaryOp.Less => limit - 1, _ => limit });
  }

}
