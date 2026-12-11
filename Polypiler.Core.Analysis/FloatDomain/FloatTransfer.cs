using System;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.FloatDomain;

/// <summary>The two binary formats of the IR: their bounds, and rounding to them towards an infinity.</summary>
public sealed class FloatFormat {

  private FloatFormat(bool single) => this.IsSingle = single;

  /// <summary>binary32, <c>f32</c>.</summary>
  public static FloatFormat Single { get; } = new(true);

  /// <summary>binary64, <c>f64</c>.</summary>
  public static FloatFormat Double { get; } = new(false);

  /// <summary>The format of a floating-point type.</summary>
  /// <param name="type"><c>f32</c> or <c>f64</c>, or a logical type of one.</param>
  /// <returns>The format.</returns>
  public static FloatFormat Of(IrType type) {
    ArgumentNullException.ThrowIfNull(type);
    return type.Representation == IrType.F32 ? Single : Double;
  }

  /// <summary>Whether this is binary32.</summary>
  public bool IsSingle { get; }

  /// <summary>The smallest positive normal number.</summary>
  public double MinNormal => this.IsSingle ? 1.17549435E-38f : 2.2250738585072014E-308;

  /// <summary>The largest finite number.</summary>
  public double MaxFinite => this.IsSingle ? float.MaxValue : double.MaxValue;

  /// <summary>The number of the format next above a number of it.</summary>
  /// <param name="value">A number of the format.</param>
  /// <returns>The next one; an infinity and a NaN stay.</returns>
  public double Next(double value) => this.IsSingle ? MathF.BitIncrement((float)value) : Math.BitIncrement(value);

  /// <summary>The number of the format next below a number of it.</summary>
  /// <param name="value">A number of the format.</param>
  /// <returns>The previous one; an infinity and a NaN stay.</returns>
  public double Previous(double value) => this.IsSingle ? MathF.BitDecrement((float)value) : Math.BitDecrement(value);

  /// <summary>
  /// The largest number of the format not above an exact value given as the nearest binary64 number
  /// and the sign of what is left over (<c>exact − nearest</c>): 0 exact, ±1 above or below, <see langword="null"/>
  /// when the remainder is not known, which rounds a step further out.
  /// </summary>
  /// <param name="nearest">The binary64 number nearest to the exact value.</param>
  /// <param name="remainder">The sign of the exact value minus <paramref name="nearest"/>.</param>
  /// <returns>The bound.</returns>
  public double Down(double nearest, int? remainder) {
    if (double.IsNaN(nearest))
      return nearest;

    var rounded = this.IsSingle ? (double)(float)nearest : nearest;
    if (rounded > nearest || (rounded == nearest && remainder is null or < 0))
      return this.Previous(rounded);

    return rounded;
  }

  /// <summary>The smallest number of the format not below an exact value given as for <see cref="Down"/>.</summary>
  /// <param name="nearest">The binary64 number nearest to the exact value.</param>
  /// <param name="remainder">The sign of the exact value minus <paramref name="nearest"/>.</param>
  /// <returns>The bound.</returns>
  public double Up(double nearest, int? remainder) {
    if (double.IsNaN(nearest))
      return nearest;

    var rounded = this.IsSingle ? (double)(float)nearest : nearest;
    if (rounded < nearest || (rounded == nearest && remainder is null or > 0))
      return this.Next(rounded);

    return rounded;
  }

  /// <summary>The largest number of the format not above an integer.</summary>
  /// <param name="value">The integer.</param>
  /// <returns>The bound.</returns>
  public double Down(BigInteger value) {
    var nearest = (double)value;
    var rounded = this.IsSingle ? (double)(float)nearest : nearest;
    while (double.IsFinite(rounded) ? Compare(rounded, value) > 0 : rounded > 0)
      rounded = this.Previous(rounded);
    while (this.Next(rounded) is var next && double.IsFinite(next) && Compare(next, value) <= 0)
      rounded = next;

    return rounded;
  }

  /// <summary>The smallest number of the format not below an integer.</summary>
  /// <param name="value">The integer.</param>
  /// <returns>The bound.</returns>
  public double Up(BigInteger value) {
    var nearest = (double)value;
    var rounded = this.IsSingle ? (double)(float)nearest : nearest;
    while (double.IsFinite(rounded) ? Compare(rounded, value) < 0 : rounded < 0)
      rounded = this.Next(rounded);
    while (this.Previous(rounded) is var previous && double.IsFinite(previous) && Compare(previous, value) >= 0)
      rounded = previous;

    return rounded;
  }

  /// <summary>The order of a finite number and an integer, exact: the integer part first, then the fraction.</summary>
  private static int Compare(double number, BigInteger integer) {
    var whole = Math.Truncate(number);
    var order = new BigInteger(whole).CompareTo(integer);
    return order != 0 ? order : (number - whole).CompareTo(0.0);
  }

}

/// <summary>
/// The transfer functions of the floating-point domain. The class of a result comes from tables over the
/// classes of the operands that hold for every binary format (the tests check them against every pair of an
/// 8-bit format); the interval from the bounds of the operands, each bound rounded outward, to the next
/// number of the format in the direction of the bound, unless the operation is exact there - the remainder
/// of a sum, product, quotient or square root is computed exactly by the error-free transformations.
/// </summary>
public static class FloatTransfer {

  // The class tables, one pair of classes at a time.

  /// <summary>The classes of the sums of values of two sets of classes, in any binary format with rounding to nearest.</summary>
  /// <param name="left">The classes of the left operand.</param>
  /// <param name="right">The classes of the right operand.</param>
  /// <returns>The classes of the sums.</returns>
  public static FloatClass AddClasses(FloatClass left, FloatClass right) => Pairs(left, right, AddPair);

  /// <summary>The classes of the differences, <c>x − y = x + (−y)</c>.</summary>
  /// <param name="left">The classes of the left operand.</param>
  /// <param name="right">The classes of the right operand.</param>
  /// <returns>The classes of the differences.</returns>
  public static FloatClass SubtractClasses(FloatClass left, FloatClass right) => AddClasses(left, FloatClasses.Negate(right));

  /// <summary>The classes of the products.</summary>
  /// <param name="left">The classes of the left operand.</param>
  /// <param name="right">The classes of the right operand.</param>
  /// <returns>The classes of the products.</returns>
  public static FloatClass MultiplyClasses(FloatClass left, FloatClass right) => Pairs(left, right, MultiplyPair);

  /// <summary>The classes of the squares <c>x · x</c> of one value: never negative, never the negative zero.</summary>
  /// <param name="operand">The classes of the value.</param>
  /// <returns>The classes of the squares.</returns>
  public static FloatClass SquareClasses(FloatClass operand) {
    var result = FloatClass.None;
    foreach (var single in Each(operand))
      result |= MultiplyPair(single, single);

    return result;
  }

  /// <summary>The classes of the quotients.</summary>
  /// <param name="left">The classes of the dividend.</param>
  /// <param name="right">The classes of the divisor.</param>
  /// <returns>The classes of the quotients.</returns>
  public static FloatClass DivideClasses(FloatClass left, FloatClass right) => Pairs(left, right, DividePair);

  /// <summary>The classes of the remainders of a truncating division, C's <c>fmod</c>, with the sign of the dividend.</summary>
  /// <param name="left">The classes of the dividend.</param>
  /// <param name="right">The classes of the divisor.</param>
  /// <returns>The classes of the remainders.</returns>
  public static FloatClass RemainderClasses(FloatClass left, FloatClass right) => Pairs(left, right, RemainderPair);

  /// <summary>The classes of the square roots: a NaN from a NaN or a negative number, −0 only from −0.</summary>
  /// <param name="operand">The classes of the operand.</param>
  /// <returns>The classes of the roots.</returns>
  public static FloatClass SqrtClasses(FloatClass operand) {
    var result = operand & (FloatClass.NaN | FloatClasses.Zero | FloatClass.PosNormal | FloatClass.PosInfinity);
    if ((operand & FloatClasses.Negative) != 0)
      result |= FloatClass.NaN;
    if ((operand & FloatClass.PosSubnormal) != 0)
      result |= FloatClass.PosSubnormal | FloatClass.PosNormal;

    return result;
  }

  /// <summary>
  /// The classes after rounding to an integral number in any direction: a NaN, an infinity and a zero
  /// stay; a non-zero finite number becomes a normal one or a zero of its sign (−0 from a negative fraction).
  /// </summary>
  /// <param name="operand">The classes of the operand.</param>
  /// <returns>The classes of the integral numbers.</returns>
  public static FloatClass RoundClasses(FloatClass operand) {
    var result = operand & (FloatClass.NaN | FloatClasses.Infinity | FloatClasses.Zero);
    if ((operand & (FloatClass.PosNormal | FloatClass.PosSubnormal)) != 0)
      result |= FloatClass.PosNormal | FloatClass.PosZero;
    if ((operand & (FloatClass.NegNormal | FloatClass.NegSubnormal)) != 0)
      result |= FloatClass.NegNormal | FloatClass.NegZero;

    return result;
  }

  private static FloatClass Pairs(FloatClass left, FloatClass right, Func<FloatClass, FloatClass, FloatClass> pair) {
    var result = FloatClass.None;
    foreach (var a in Each(left))
      foreach (var b in Each(right))
        result |= pair(a, b);

    return result;
  }

  private static System.Collections.Generic.IEnumerable<FloatClass> Each(FloatClass classes) {
    for (var bit = 0; bit < 9; ++bit)
      if (((int)classes & (1 << bit)) != 0)
        yield return (FloatClass)(1 << bit);
  }

  private static bool IsNegative(FloatClass single) => (single & FloatClasses.SignSet) != 0;

  private static bool IsZero(FloatClass single) => (single & FloatClasses.Zero) != 0;

  private static bool IsInfinite(FloatClass single) => (single & FloatClasses.Infinity) != 0;

  private static bool IsSubnormal(FloatClass single) => (single & (FloatClass.NegSubnormal | FloatClass.PosSubnormal)) != 0;

  /// <summary>Classes of one sign from magnitudes given as positive classes.</summary>
  private static FloatClass Signed(bool negative, FloatClass magnitudes) => negative ? FloatClasses.Negate(magnitudes) : magnitudes;

  private static FloatClass AddPair(FloatClass a, FloatClass b) {
    if (a == FloatClass.NaN || b == FloatClass.NaN)
      return FloatClass.NaN;
    if (IsInfinite(a) && IsInfinite(b))
      return a == b ? a : FloatClass.NaN;
    if (IsInfinite(a))
      return a;
    if (IsInfinite(b))
      return b;
    if (IsZero(a) && IsZero(b))
      return a == b ? a : FloatClass.PosZero;
    if (IsZero(a))
      return b;
    if (IsZero(b))
      return a;

    if (IsNegative(a) == IsNegative(b)) {
      // The magnitudes add: two subnormals may carry into the normal range, two normals may overflow.
      var magnitude = IsSubnormal(a) && IsSubnormal(b) ? FloatClass.PosSubnormal | FloatClass.PosNormal
        : IsSubnormal(a) || IsSubnormal(b) ? FloatClass.PosNormal
        : FloatClass.PosNormal | FloatClass.PosInfinity;
      return Signed(IsNegative(a), magnitude);
    }

    // Opposite signs: the difference of the magnitudes is exact below the normal range, +0 when they cancel.
    if (IsSubnormal(a) && IsSubnormal(b))
      return FloatClass.PosZero | FloatClass.PosSubnormal | FloatClass.NegSubnormal;
    if (IsSubnormal(a) || IsSubnormal(b))
      return Signed(IsNegative(IsSubnormal(a) ? b : a), FloatClass.PosNormal | FloatClass.PosSubnormal);

    return FloatClass.PosZero | FloatClass.PosSubnormal | FloatClass.NegSubnormal | FloatClass.PosNormal | FloatClass.NegNormal;
  }

  private static FloatClass MultiplyPair(FloatClass a, FloatClass b) {
    if (a == FloatClass.NaN || b == FloatClass.NaN)
      return FloatClass.NaN;

    var negative = IsNegative(a) != IsNegative(b);
    if ((IsInfinite(a) && IsZero(b)) || (IsZero(a) && IsInfinite(b)))
      return FloatClass.NaN;
    if (IsInfinite(a) || IsInfinite(b))
      return Signed(negative, FloatClass.PosInfinity);
    if (IsZero(a) || IsZero(b))
      return Signed(negative, FloatClass.PosZero);

    // A product of two subnormals is below the normal range, one with a normal number cannot overflow.
    var magnitude = IsSubnormal(a) && IsSubnormal(b) ? FloatClass.PosZero | FloatClass.PosSubnormal
      : IsSubnormal(a) || IsSubnormal(b) ? FloatClass.PosZero | FloatClass.PosSubnormal | FloatClass.PosNormal
      : FloatClass.PosZero | FloatClass.PosSubnormal | FloatClass.PosNormal | FloatClass.PosInfinity;
    return Signed(negative, magnitude);
  }

  private static FloatClass DividePair(FloatClass a, FloatClass b) {
    if (a == FloatClass.NaN || b == FloatClass.NaN)
      return FloatClass.NaN;

    var negative = IsNegative(a) != IsNegative(b);
    if ((IsInfinite(a) && IsInfinite(b)) || (IsZero(a) && IsZero(b)))
      return FloatClass.NaN;
    if (IsInfinite(a) || IsZero(b))
      return Signed(negative, FloatClass.PosInfinity);
    if (IsZero(a) || IsInfinite(b))
      return Signed(negative, FloatClass.PosZero);

    // A subnormal quotient of two subnormals stays above the subnormal range only in the formats with many digits.
    var magnitude = IsSubnormal(b) && !IsSubnormal(a) ? FloatClass.PosNormal | FloatClass.PosInfinity
      : IsSubnormal(a) && IsSubnormal(b) ? FloatClass.PosNormal | FloatClass.PosSubnormal
      : IsSubnormal(a) ? FloatClass.PosZero | FloatClass.PosSubnormal | FloatClass.PosNormal
      : FloatClass.PosZero | FloatClass.PosSubnormal | FloatClass.PosNormal | FloatClass.PosInfinity;
    return Signed(negative, magnitude);
  }

  private static FloatClass RemainderPair(FloatClass a, FloatClass b) {
    if (a == FloatClass.NaN || b == FloatClass.NaN || IsInfinite(a) || IsZero(b))
      return FloatClass.NaN;
    if (IsZero(a) || IsInfinite(b))
      return a;

    // |r| < |b| and |r| <= |a|, exact, with the sign of a; a zero remainder keeps that sign too.
    return Signed(IsNegative(a), IsSubnormal(a) ? FloatClass.PosZero | FloatClass.PosSubnormal : FloatClass.PosZero | FloatClass.PosSubnormal | FloatClass.PosNormal);
  }

  // Facts.

  /// <summary>Narrows a fact to what its format can hold: a subnormal class where the interval stays clear of the subnormal range, a normal class where it stays inside it.</summary>
  /// <param name="fact">The fact.</param>
  /// <param name="format">The format of the value.</param>
  /// <returns>The narrowed fact.</returns>
  public static FloatFact Fit(FloatFact fact, FloatFormat format) {
    ArgumentNullException.ThrowIfNull(format);
    if (!fact.HasNumbers)
      return fact;

    var classes = fact.Classes;
    var (low, high, min) = (fact.Low, fact.High, format.MinNormal);
    if (low >= min || high <= 0)
      classes &= ~FloatClass.PosSubnormal;
    if (high <= -min || low >= 0)
      classes &= ~FloatClass.NegSubnormal;
    if (high < min || low > format.MaxFinite)
      classes &= ~FloatClass.PosNormal;
    if (low > -min || high < -format.MaxFinite)
      classes &= ~FloatClass.NegNormal;

    return FloatFact.Of(classes, fact.Min, fact.Max, fact.Integral);
  }

  /// <summary>The negated values: classes mirrored, interval mirrored, integral kept.</summary>
  /// <param name="operand">The fact of the operand.</param>
  /// <returns>The fact of the negation.</returns>
  public static FloatFact Negate(FloatFact operand)
    => FloatFact.Of(FloatClasses.Negate(operand.Classes), operand.HasNumbers ? -operand.High : null, operand.HasNumbers ? -operand.Low : null, operand.Integral);

  /// <summary>The absolute values: the magnitudes of the classes, a NaN a NaN.</summary>
  /// <param name="operand">The fact of the operand.</param>
  /// <returns>The fact of the absolute value.</returns>
  public static FloatFact Abs(FloatFact operand) {
    if (!operand.HasNumbers)
      return FloatFact.Of(FloatClasses.Magnitude(operand.Classes), null, null, operand.Integral);

    var (low, high) = operand.Low >= 0 ? (operand.Low, operand.High)
      : operand.High <= 0 ? (-operand.High, -operand.Low)
      : (0.0, Math.Max(-operand.Low, operand.High));
    return FloatFact.Of(FloatClasses.Magnitude(operand.Classes), low, high, operand.Integral);
  }

  /// <summary>The magnitude of one value with the sign of another; the sign of a NaN may be either.</summary>
  /// <param name="magnitude">The fact of the value whose magnitude is taken.</param>
  /// <param name="sign">The fact of the value whose sign is taken.</param>
  /// <returns>The fact of the result.</returns>
  public static FloatFact CopySign(FloatFact magnitude, FloatFact sign) {
    if (magnitude.IsUnreachable || sign.IsUnreachable)
      return FloatFact.Unreachable;

    var absolute = Abs(magnitude);
    var negative = (sign.Classes & (FloatClasses.SignSet | FloatClass.NaN)) != 0;
    var positive = (sign.Classes & (FloatClasses.SignClear | FloatClass.NaN)) != 0;
    var result = FloatFact.Unreachable;
    if (positive)
      result = absolute;
    if (negative)
      result = FloatDomain.Instance.Join(result, Negate(absolute));

    return result;
  }

  /// <summary>The sums in a format.</summary>
  /// <param name="left">The fact of the left operand.</param>
  /// <param name="right">The fact of the right operand.</param>
  /// <param name="format">The format of the operation.</param>
  /// <returns>The fact of the sum.</returns>
  public static FloatFact Add(FloatFact left, FloatFact right, FloatFormat format) {
    ArgumentNullException.ThrowIfNull(format);
    var classes = AddClasses(left.Classes, right.Classes);
    double? low = null, high = null;
    if (left.HasNumbers && right.HasNumbers) {
      low = format.Down(Sum(left.Low, right.Low, out var below), below);
      high = format.Up(Sum(left.High, right.High, out var above), above);
    }

    return Fit(FloatFact.Of(classes, low, high, false), format);
  }

  /// <summary>The differences in a format: the sums with the negated right operand.</summary>
  /// <param name="left">The fact of the left operand.</param>
  /// <param name="right">The fact of the right operand.</param>
  /// <param name="format">The format of the operation.</param>
  /// <returns>The fact of the difference.</returns>
  public static FloatFact Subtract(FloatFact left, FloatFact right, FloatFormat format) => Add(left, Negate(right), format);

  /// <summary>The products in a format.</summary>
  /// <param name="left">The fact of the left operand.</param>
  /// <param name="right">The fact of the right operand.</param>
  /// <param name="format">The format of the operation.</param>
  /// <returns>The fact of the product.</returns>
  public static FloatFact Multiply(FloatFact left, FloatFact right, FloatFormat format) {
    ArgumentNullException.ThrowIfNull(format);
    var classes = MultiplyClasses(left.Classes, right.Classes);
    var (low, high) = left.HasNumbers && right.HasNumbers ? Corners(left, right, format, Product) : (null, null);
    return Fit(FloatFact.Of(classes, low, high, false), format);
  }

  /// <summary>The square <c>x · x</c> of one value in a format.</summary>
  /// <param name="operand">The fact of the value.</param>
  /// <param name="format">The format of the operation.</param>
  /// <returns>The fact of the square.</returns>
  public static FloatFact Square(FloatFact operand, FloatFormat format) {
    ArgumentNullException.ThrowIfNull(format);
    var classes = SquareClasses(operand.Classes);
    if (!operand.HasNumbers)
      return FloatFact.Of(classes, null, null, false);

    var magnitude = Abs(operand);
    var low = format.Down(Product(magnitude.Low, magnitude.Low, out var below), below);
    var high = format.Up(Product(magnitude.High, magnitude.High, out var above), above);
    return Fit(FloatFact.Of(classes, Math.Max(low, 0), high, false), format);
  }

  /// <summary>The quotients in a format; no interval when the divisor may be zero.</summary>
  /// <param name="left">The fact of the dividend.</param>
  /// <param name="right">The fact of the divisor.</param>
  /// <param name="format">The format of the operation.</param>
  /// <returns>The fact of the quotient.</returns>
  public static FloatFact Divide(FloatFact left, FloatFact right, FloatFormat format) {
    ArgumentNullException.ThrowIfNull(format);
    var classes = DivideClasses(left.Classes, right.Classes);
    var (low, high) = left.HasNumbers && right.HasNumbers && (right.Low > 0 || right.High < 0) ? Corners(left, right, format, Quotient) : (null, null);
    return Fit(FloatFact.Of(classes, low, high, false), format);
  }

  /// <summary>The remainders of a truncating division: classes only, with the sign of the dividend.</summary>
  /// <param name="left">The fact of the dividend.</param>
  /// <param name="right">The fact of the divisor.</param>
  /// <param name="format">The format of the operation.</param>
  /// <returns>The fact of the remainder.</returns>
  public static FloatFact Remainder(FloatFact left, FloatFact right, FloatFormat format) {
    ArgumentNullException.ThrowIfNull(format);
    var classes = RemainderClasses(left.Classes, right.Classes);
    // |r| <= |a|: the remainder lies between zero and the dividend.
    var (low, high) = left.HasNumbers ? (Math.Min(left.Low, 0), Math.Max(left.High, 0)) : (double.NegativeInfinity, double.PositiveInfinity);
    return Fit(FloatFact.Of(classes, low, high, left.Integral && right.Integral), format);
  }

  /// <summary>The square roots in a format.</summary>
  /// <param name="operand">The fact of the operand.</param>
  /// <param name="format">The format of the operation.</param>
  /// <returns>The fact of the root.</returns>
  public static FloatFact Sqrt(FloatFact operand, FloatFormat format) {
    ArgumentNullException.ThrowIfNull(format);
    var classes = SqrtClasses(operand.Classes);
    if (!operand.HasNumbers || operand.High < 0)
      return Fit(FloatFact.Of(classes, null, null, false), format);

    var low = format.Down(Root(Math.Max(operand.Low, 0), out var below), below);
    var high = format.Up(Root(operand.High, out var above), above);
    return Fit(FloatFact.Of(classes, low, high, false), format);
  }

  /// <summary>
  /// <c>a · b + c</c> rounded once: the classes and the interval of the product, added, both rounded outward.
  /// The exact product is not a number of the format, so a sum that may be zero may also round to a zero of
  /// either sign: <c>fma(-0.5, -5E-324, -5E-324)</c> is <c>-0</c>.
  /// </summary>
  /// <param name="a">The fact of the first factor.</param>
  /// <param name="b">The fact of the second factor.</param>
  /// <param name="c">The fact of the addend.</param>
  /// <param name="format">The format of the operation.</param>
  /// <returns>The fact of the result.</returns>
  public static FloatFact FusedMultiplyAdd(FloatFact a, FloatFact b, FloatFact c, FloatFormat format) {
    var sum = Add(Multiply(a, b, format), c, format);
    return sum.HasNumbers && sum.Low <= 0 && sum.High >= 0 ? FloatFact.Of(sum.Classes | FloatClasses.Zero, sum.Min, sum.Max, sum.Integral) : sum;
  }

  /// <summary>The smaller (<see langword="true"/>) or larger of two values, a NaN if either is one.</summary>
  /// <param name="left">The fact of the left operand.</param>
  /// <param name="right">The fact of the right operand.</param>
  /// <param name="smaller">Whether the smaller is taken.</param>
  /// <returns>The fact of the result.</returns>
  public static FloatFact MinMax(FloatFact left, FloatFact right, bool smaller) {
    if (left.IsUnreachable || right.IsUnreachable)
      return FloatFact.Unreachable;

    var nan = (left.Classes | right.Classes) & FloatClass.NaN;
    if (!left.HasNumbers || !right.HasNumbers)
      return FloatFact.Of(nan, null, null, false);

    var low = smaller ? Math.Min(left.Low, right.Low) : Math.Max(left.Low, right.Low);
    var high = smaller ? Math.Min(left.High, right.High) : Math.Max(left.High, right.High);
    return FloatFact.Of(nan | ((left.Classes | right.Classes) & FloatClasses.Numbers), low, high, left.Integral && right.Integral);
  }

  /// <summary>One of two values or a NaN, as an operation that picks an operand does: the join, with a NaN only when <paramref name="nanOnlyFromBoth"/> is false or both may be one.</summary>
  /// <param name="left">The fact of the left operand.</param>
  /// <param name="right">The fact of the right operand.</param>
  /// <param name="nanOnlyFromBoth">Whether a NaN operand is ignored, so the result is a NaN only when both are.</param>
  /// <returns>The fact of the result.</returns>
  public static FloatFact Either(FloatFact left, FloatFact right, bool nanOnlyFromBoth) {
    if (left.IsUnreachable || right.IsUnreachable)
      return FloatFact.Unreachable;

    var joined = FloatDomain.Instance.Join(left, right);
    return nanOnlyFromBoth && !(left.CanBeNaN && right.CanBeNaN) ? FloatDomain.Instance.Meet(joined, FloatFact.Of(FloatClasses.Numbers, null, null, false)) : joined;
  }

  /// <summary>Rounding to an integral number, by a monotone rounding function: integral, each bound rounded the same way.</summary>
  /// <param name="operand">The fact of the operand.</param>
  /// <param name="round">The rounding, as the format computes it.</param>
  /// <param name="format">The format of the value.</param>
  /// <returns>The fact of the result.</returns>
  public static FloatFact Round(FloatFact operand, Func<double, double> round, FloatFormat format) {
    ArgumentNullException.ThrowIfNull(round);
    ArgumentNullException.ThrowIfNull(format);
    var classes = RoundClasses(operand.Classes);
    return operand.HasNumbers ? Fit(FloatFact.Of(classes, round(operand.Low), round(operand.High), true), format) : FloatFact.Of(classes, null, null, true);
  }

  /// <summary>An integer converted to a format: never a NaN, never −0, integral, the bounds rounded outward; an infinity only past the largest number of the format.</summary>
  /// <param name="min">The smallest value of the integer.</param>
  /// <param name="max">The largest value of the integer.</param>
  /// <param name="format">The format converted to.</param>
  /// <returns>The fact of the result.</returns>
  public static FloatFact FromInteger(BigInteger min, BigInteger max, FloatFormat format) {
    ArgumentNullException.ThrowIfNull(format);
    if (min > max)
      return FloatFact.Unreachable;

    var (low, high) = (format.Down(min), format.Up(max));
    var classes = (min < 0 ? FloatClass.NegNormal : FloatClass.None) | (min <= 0 && max >= 0 ? FloatClass.PosZero : FloatClass.None) | (max > 0 ? FloatClass.PosNormal : FloatClass.None)
      | (double.IsNegativeInfinity(low) ? FloatClass.NegInfinity : FloatClass.None) | (double.IsPositiveInfinity(high) ? FloatClass.PosInfinity : FloatClass.None);
    return FloatFact.Of(classes, low, high, true);
  }

  /// <summary>A binary32 value widened to binary64: exact; a subnormal one becomes normal.</summary>
  /// <param name="operand">The fact of the binary32 value.</param>
  /// <returns>The fact of the binary64 value.</returns>
  public static FloatFact Extend(FloatFact operand) {
    var classes = operand.Classes;
    if ((classes & FloatClass.PosSubnormal) != 0)
      classes = (classes & ~FloatClass.PosSubnormal) | FloatClass.PosNormal;
    if ((classes & FloatClass.NegSubnormal) != 0)
      classes = (classes & ~FloatClass.NegSubnormal) | FloatClass.NegNormal;

    return FloatFact.Of(classes, operand.Min, operand.Max, operand.Integral);
  }

  /// <summary>A binary64 value rounded to binary32: a normal one may overflow to an infinity or fall to a subnormal or a zero, a subnormal one to a zero.</summary>
  /// <param name="operand">The fact of the binary64 value.</param>
  /// <returns>The fact of the binary32 value.</returns>
  public static FloatFact Narrow(FloatFact operand) {
    var classes = operand.Classes & (FloatClass.NaN | FloatClasses.Infinity | FloatClasses.Zero);
    if ((operand.Classes & FloatClass.PosNormal) != 0)
      classes |= FloatClass.PosNormal | FloatClass.PosSubnormal | FloatClass.PosZero | FloatClass.PosInfinity;
    if ((operand.Classes & FloatClass.NegNormal) != 0)
      classes |= FloatClass.NegNormal | FloatClass.NegSubnormal | FloatClass.NegZero | FloatClass.NegInfinity;
    if ((operand.Classes & FloatClass.PosSubnormal) != 0)
      classes |= FloatClass.PosSubnormal | FloatClass.PosZero;
    if ((operand.Classes & FloatClass.NegSubnormal) != 0)
      classes |= FloatClass.NegSubnormal | FloatClass.NegZero;

    if (!operand.HasNumbers)
      return FloatFact.Of(classes, null, null, false);

    // Rounding to nearest is monotone, so the bounds rounded the same way bound every result exactly.
    return Fit(FloatFact.Of(classes, (float)operand.Low, (float)operand.High, operand.Integral), FloatFormat.Single);
  }

  /// <summary>A value never below zero and never −0 apart from the NaN of a NaN operand, as <c>e^x</c>, <c>2^x</c>, <c>10^x</c> and the hypotenuse are.</summary>
  /// <param name="operands">The facts of the operands.</param>
  /// <returns>The fact of the result.</returns>
  public static FloatFact NonNegative(params FloatFact[] operands) {
    ArgumentNullException.ThrowIfNull(operands);
    if (Array.Exists(operands, operand => operand.IsUnreachable))
      return FloatFact.Unreachable;

    var nan = Array.Exists(operands, operand => operand.CanBeNaN) ? FloatClass.NaN : FloatClass.None;
    return FloatFact.Of(nan | FloatClasses.SignClear, 0, null, false);
  }

  // Interval arithmetic with the exact sign of what rounding left over.

  private static (double? Low, double? High) Corners(FloatFact left, FloatFact right, FloatFormat format, Func<double, double, int?, (double, int?)> operation) {
    double low = double.PositiveInfinity, high = double.NegativeInfinity;
    foreach (var a in new[] { left.Low, left.High })
      foreach (var b in new[] { right.Low, right.High }) {
        var nearest = operation(a, b, null);
        if (double.IsNaN(nearest.Item1))
          return (null, null);

        low = Math.Min(low, format.Down(nearest.Item1, nearest.Item2));
        high = Math.Max(high, format.Up(nearest.Item1, nearest.Item2));
      }

    return (low, high);
  }

  private static (double, int?) Product(double a, double b, int? _) => (Product(a, b, out var remainder), remainder);

  private static (double, int?) Quotient(double a, double b, int? _) => (Quotient(a, b, out var remainder), remainder);

  /// <summary>Below this magnitude the error-free transformations may lose the remainder to underflow.</summary>
  private const double Tiny = 1e-290;

  /// <summary>The nearest binary64 sum and the sign of the exact sum minus it (TwoSum, Knuth).</summary>
  private static double Sum(double a, double b, out int? remainder) {
    var sum = a + b;
    if (!double.IsFinite(sum)) {
      remainder = double.IsInfinity(a) || double.IsInfinity(b) ? 0 : null;
      return sum;
    }

    var bv = sum - a;
    var av = sum - bv;
    remainder = Math.Sign((a - av) + (b - bv));
    return sum;
  }

  /// <summary>The nearest binary64 product and the sign of the exact product minus it, by a fused multiply-add.</summary>
  private static double Product(double a, double b, out int? remainder) {
    var product = a * b;
    if (double.IsInfinity(a) || double.IsInfinity(b) || a == 0 || b == 0)
      remainder = 0;
    else if (!double.IsFinite(product) || Math.Abs(product) < Tiny)
      remainder = null;
    else
      remainder = Math.Sign(Math.FusedMultiplyAdd(a, b, -product));

    return product;
  }

  /// <summary>The nearest binary64 quotient and the sign of the exact quotient minus it: that of <c>(a − q·b) / b</c>.</summary>
  private static double Quotient(double a, double b, out int? remainder) {
    var quotient = a / b;
    if (double.IsInfinity(a) || double.IsInfinity(b) || a == 0)
      remainder = 0;
    else if (!double.IsFinite(quotient) || Math.Abs(quotient) < Tiny || Math.Abs(a) < Tiny)
      remainder = null;
    else
      remainder = Math.Sign(Math.FusedMultiplyAdd(-quotient, b, a)) * Math.Sign(b);

    return quotient;
  }

  /// <summary>The nearest binary64 square root and the sign of the exact root minus it: that of <c>x − s²</c>.</summary>
  private static double Root(double x, out int? remainder) {
    var root = Math.Sqrt(x);
    if (x == 0 || double.IsInfinity(x))
      remainder = 0;
    else if (x < Tiny)
      remainder = null;
    else
      remainder = Math.Sign(Math.FusedMultiplyAdd(-root, root, x));

    return root;
  }

}
