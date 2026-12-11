using System;
using System.Numerics;

namespace Polypiler.Core.Types.SoftFloat;

/// <summary>
/// The operations of #116 for any format whose encodings decode exactly and whose rounding is
/// <see cref="IFloatFormat.Round"/>: each computes the exact result with <see cref="BigInteger"/>
/// fractions and rounds it once, after the special values of IEEE 754-2019 §6 and §7 have been
/// decided as Berkeley SoftFloat 3 decides them. A format states its codec; the arithmetic is shared,
/// so that no format computes through another and rounds twice.
/// </summary>
public abstract class ExactArithmeticFormat : IArithmeticFloatFormat {

  /// <summary>Creates the format of a descriptor.</summary>
  /// <param name="descriptor">The registered type.</param>
  protected ExactArithmeticFormat(TypeDescriptor descriptor) {
    ArgumentNullException.ThrowIfNull(descriptor);
    this.Descriptor = descriptor;
  }

  /// <inheritdoc />
  public TypeDescriptor Descriptor { get; }

  /// <inheritdoc />
  public int StorageBits => this.Descriptor.StorageBits;

  /// <inheritdoc />
  public abstract UInt128? CanonicalNaN { get; }

  /// <summary>The mask of the storage bits.</summary>
  protected UInt128 StorageMask => this.StorageBits == 128 ? UInt128.MaxValue : (UInt128.One << this.StorageBits) - 1;

  /// <inheritdoc />
  public abstract ExactFloat Decode(UInt128 bits);

  /// <inheritdoc />
  public abstract FloatResult Round(bool negative, BigInteger numerator, BigInteger denominator, FloatContext context);

  /// <summary>The encoding of a zero.</summary>
  /// <param name="negative">The sign.</param>
  /// <returns>The encoding.</returns>
  protected abstract UInt128 EncodeZero(bool negative);

  /// <summary>The encoding of an infinity, or what the range policy makes of it in a format without one.</summary>
  /// <param name="negative">The sign.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The encoding.</returns>
  protected abstract FloatResult EncodeInfinity(bool negative, FloatContext context);

  /// <summary>The encoding of a NaN: its payload kept and quieted under <see cref="NanPolicy.Propagate"/>, the canonical NaN under <see cref="NanPolicy.Canonical"/>.</summary>
  /// <param name="value">The NaN.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The encoding.</returns>
  protected abstract FloatResult EncodeNaN(ExactFloat value, FloatContext context);

  /// <inheritdoc />
  public FloatResult Encode(ExactFloat value, FloatContext context) => value.Kind switch {
    FloatKind.NaN => this.EncodeNaN(value, context),
    FloatKind.Infinity => this.EncodeInfinity(value.Negative, context),
    FloatKind.Zero => new(this.EncodeZero(value.Negative)),
    _ => this.RoundFinite(value, context)
  };

  private FloatResult RoundFinite(ExactFloat value, FloatContext context) {
    var (numerator, denominator) = value.Fraction();
    return this.Round(value.Negative, numerator, denominator, context);
  }

  /// <summary>The result of an invalid operation: the canonical NaN, flagged.</summary>
  /// <param name="context">The environment.</param>
  /// <returns>The result.</returns>
  protected virtual FloatResult Invalid(FloatContext context)
    => new(this.CanonicalNaN ?? throw new InvalidOperationException($"{this.Descriptor.Id} has no NaN"), FloatFlags.Invalid);

  /// <summary>The NaN result of operands of which one at least is NaN (IEEE 754-2019 §6.2.3).</summary>
  /// <param name="context">The environment.</param>
  /// <param name="operands">The decoded operands, in order.</param>
  /// <returns>The first NaN quieted, or the canonical NaN; <see cref="FloatFlags.Invalid"/> when one signals.</returns>
  protected FloatResult PropagateNaN(FloatContext context, params ReadOnlySpan<ExactFloat> operands) {
    var flags = FloatFlags.None;
    ExactFloat? first = null;
    foreach (var operand in operands)
      if (operand.IsNaN) {
        if (operand.Signaling)
          flags |= FloatFlags.Invalid;
        first ??= operand;
      }

    var quiet = context.Nan == NanPolicy.Canonical ? new(this.CanonicalNaN!.Value) : this.EncodeNaN(first!.Value with { Signaling = false }, context);
    return quiet with { Flags = quiet.Flags | flags };
  }

  /// <summary>The signed sum <c>a + b</c> of two finite values as a fraction: the sign and the magnitude.</summary>
  private static (bool Negative, BigInteger Numerator, BigInteger Denominator) Sum(ExactFloat a, ExactFloat b) {
    var (an, ad) = a.Fraction();
    var (bn, bd) = b.Fraction();
    var numerator = (a.Negative ? -an : an) * bd + (b.Negative ? -bn : bn) * ad;
    return (numerator.Sign < 0, BigInteger.Abs(numerator), ad * bd);
  }

  /// <inheritdoc />
  public virtual FloatResult Add(UInt128 a, UInt128 b, FloatContext context) => this.AddValues(this.Decode(a), this.Decode(b), context);

  /// <inheritdoc />
  public virtual FloatResult Subtract(UInt128 a, UInt128 b, FloatContext context) {
    var y = this.Decode(b);
    return this.AddValues(this.Decode(a), y.IsNaN ? y : y.Negate(), context);
  }

  /// <summary>The rounded sum of two decoded values.</summary>
  /// <param name="x">The first.</param>
  /// <param name="y">The second.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The sum.</returns>
  protected FloatResult AddValues(ExactFloat x, ExactFloat y, FloatContext context) {
    if (x.IsNaN || y.IsNaN)
      return this.PropagateNaN(context, x, y);
    if (x.Kind == FloatKind.Infinity)
      return y.Kind == FloatKind.Infinity && y.Negative != x.Negative ? this.Invalid(context) : this.EncodeInfinity(x.Negative, context);
    if (y.Kind == FloatKind.Infinity)
      return this.EncodeInfinity(y.Negative, context);

    var (negative, numerator, denominator) = Sum(x, y);
    if (numerator.IsZero)
      return new(this.EncodeZero(x.Kind == FloatKind.Zero && y.Kind == FloatKind.Zero && x.Negative == y.Negative ? x.Negative : context.Mode == RoundingMode.Down));
    return this.Round(negative, numerator, denominator, context);
  }

  /// <inheritdoc />
  public virtual FloatResult Multiply(UInt128 a, UInt128 b, FloatContext context) {
    var (x, y) = (this.Decode(a), this.Decode(b));
    if (x.IsNaN || y.IsNaN)
      return this.PropagateNaN(context, x, y);

    var negative = x.Negative != y.Negative;
    if (x.Kind == FloatKind.Infinity || y.Kind == FloatKind.Infinity)
      return x.Kind == FloatKind.Zero || y.Kind == FloatKind.Zero ? this.Invalid(context) : this.EncodeInfinity(negative, context);
    if (x.Kind == FloatKind.Zero || y.Kind == FloatKind.Zero)
      return new(this.EncodeZero(negative));

    var (xn, xd) = x.Fraction();
    var (yn, yd) = y.Fraction();
    return this.Round(negative, xn * yn, xd * yd, context);
  }

  /// <inheritdoc />
  public virtual FloatResult Divide(UInt128 a, UInt128 b, FloatContext context) {
    var (x, y) = (this.Decode(a), this.Decode(b));
    if (x.IsNaN || y.IsNaN)
      return this.PropagateNaN(context, x, y);

    var negative = x.Negative != y.Negative;
    if (x.Kind == FloatKind.Infinity)
      return y.Kind == FloatKind.Infinity ? this.Invalid(context) : this.EncodeInfinity(negative, context);
    if (y.Kind == FloatKind.Infinity)
      return new(this.EncodeZero(negative));
    if (y.Kind == FloatKind.Zero) {
      if (x.Kind == FloatKind.Zero)
        return this.Invalid(context);
      var infinity = this.EncodeInfinity(negative, context);
      return infinity with { Flags = infinity.Flags | FloatFlags.DivideByZero };
    }

    if (x.Kind == FloatKind.Zero)
      return new(this.EncodeZero(negative));

    var (xn, xd) = x.Fraction();
    var (yn, yd) = y.Fraction();
    return this.Round(negative, xn * yd, xd * yn, context);
  }

  /// <inheritdoc />
  public virtual FloatResult Remainder(UInt128 a, UInt128 b, FloatContext context) => this.RemainderOf(a, b, context, truncating: true);

  /// <summary>
  /// The IEEE 754-2019 §5.3.1 <c>remainder</c>: <c>a − n·b</c> with <c>n</c> the integer nearest
  /// <c>a / b</c>, a tie to even; exact. Berkeley TestFloat's <c>_rem</c> vectors test this one.
  /// </summary>
  /// <param name="a">The dividend.</param>
  /// <param name="b">The divisor.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The remainder.</returns>
  public virtual FloatResult IeeeRemainder(UInt128 a, UInt128 b, FloatContext context) => this.RemainderOf(a, b, context, truncating: false);

  private FloatResult RemainderOf(UInt128 a, UInt128 b, FloatContext context, bool truncating) {
    var (x, y) = (this.Decode(a), this.Decode(b));
    if (x.IsNaN || y.IsNaN)
      return this.PropagateNaN(context, x, y);
    if (x.Kind == FloatKind.Infinity || y.Kind == FloatKind.Zero)
      return this.Invalid(context);
    if (y.Kind == FloatKind.Infinity || x.Kind == FloatKind.Zero)
      return this.Encode(x, context);

    var (xn, xd) = x.Fraction();
    var (yn, yd) = y.Fraction();
    var quotient = truncating
      ? BigInteger.Divide(xn * yd, xd * yn)
      : ExactRounding.ToInteger(false, xn * yd, xd * yn, RoundingMode.NearestEven, out _);
    var numerator = xn * yd - quotient * yn * xd;
    if (numerator.IsZero)
      return new(this.EncodeZero(x.Negative));
    return this.Round(x.Negative != (numerator.Sign < 0), BigInteger.Abs(numerator), xd * yd, context);
  }

  /// <summary>
  /// The correctly rounded square root: the integer root of the scaled radicand with a sticky bit
  /// below the rounding position, so that one rounding of the binary result is exact.
  /// </summary>
  /// <param name="a">The operand.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The rounded root.</returns>
  public virtual FloatResult SquareRoot(UInt128 a, FloatContext context) {
    var x = this.Decode(a);
    if (x.IsNaN)
      return this.PropagateNaN(context, x);
    if (x.Kind == FloatKind.Zero)
      return new(this.EncodeZero(x.Negative));
    if (x.Negative)
      return this.Invalid(context);
    if (x.Kind == FloatKind.Infinity)
      return this.EncodeInfinity(false, context);

    var (numerator, denominator) = x.Fraction();
    var radicand = numerator * denominator;
    var shift = Math.Max(0, this.StorageBits + 8 - (int)(radicand.GetBitLength() / 2));
    var scaled = radicand << (2 * shift);
    var root = IntegerSquareRoot(scaled);
    var scale = denominator << shift;
    if (root * root != scaled) {
      root = (root << 1) | 1;
      scale <<= 1;
    }

    return this.Round(false, root, scale, context);
  }

  /// <summary>The fused <c>a · b + c</c>, rounded once.</summary>
  /// <param name="a">The first factor.</param>
  /// <param name="b">The second factor.</param>
  /// <param name="c">The addend.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The rounded result.</returns>
  public virtual FloatResult MultiplyAdd(UInt128 a, UInt128 b, UInt128 c, FloatContext context) {
    var (x, y, z) = (this.Decode(a), this.Decode(b), this.Decode(c));
    var productInfinite = x.Kind == FloatKind.Infinity || y.Kind == FloatKind.Infinity;
    var productZero = x.Kind == FloatKind.Zero || y.Kind == FloatKind.Zero;
    if (!x.IsNaN && !y.IsNaN && productInfinite && productZero) {
      var invalid = z.IsNaN ? this.PropagateNaN(context, z) : this.Invalid(context);
      return invalid with { Flags = invalid.Flags | FloatFlags.Invalid };
    }

    if (x.IsNaN || y.IsNaN || z.IsNaN)
      return this.PropagateNaN(context, x, y, z);

    var negative = x.Negative != y.Negative;
    if (productInfinite)
      return z.Kind == FloatKind.Infinity && z.Negative != negative ? this.Invalid(context) : this.EncodeInfinity(negative, context);
    if (z.Kind == FloatKind.Infinity)
      return this.EncodeInfinity(z.Negative, context);

    var (xn, xd) = x.Fraction();
    var (yn, yd) = y.Fraction();
    var (pn, pd) = (xn * yn, xd * yd);
    var (zn, zd) = z.Fraction();
    var sum = (negative ? -pn : pn) * zd + (z.Negative ? -zn : zn) * pd;
    if (sum.IsZero)
      return new(this.EncodeZero(productZero && z.Kind == FloatKind.Zero && negative == z.Negative ? negative : context.Mode == RoundingMode.Down));
    return this.Round(sum.Sign < 0, BigInteger.Abs(sum), pd * zd, context);
  }

  /// <inheritdoc />
  public virtual UInt128 Negate(UInt128 a) => a ^ (UInt128.One << (this.StorageBits - 1));

  /// <inheritdoc />
  public virtual UInt128 Abs(UInt128 a) => a & ~(UInt128.One << (this.StorageBits - 1)) & this.StorageMask;

  /// <inheritdoc />
  public virtual FloatOrdering Compare(UInt128 a, UInt128 b, out FloatFlags flags) {
    var (x, y) = (this.Decode(a), this.Decode(b));
    flags = (x.IsNaN && x.Signaling) || (y.IsNaN && y.Signaling) ? FloatFlags.Invalid : FloatFlags.None;
    if (x.IsNaN || y.IsNaN)
      return FloatOrdering.Unordered;

    var order = Rank(x).CompareTo(Rank(y));
    if (order == 0 && x.Kind == FloatKind.Finite) {
      var (xn, xd) = x.Fraction();
      var (yn, yd) = y.Fraction();
      order = (x.Negative ? -1 : 1) * (xn * yd).CompareTo(yn * xd);
    }

    return order < 0 ? FloatOrdering.Less : order > 0 ? FloatOrdering.Greater : FloatOrdering.Equal;
  }

  /// <summary>The coarse order of a value: −∞, negative, zero, positive, +∞.</summary>
  private static int Rank(ExactFloat value) => value.Kind switch {
    FloatKind.Infinity => value.Negative ? -2 : 2,
    FloatKind.Finite => value.Negative ? -1 : 1,
    _ => 0
  };

  /// <summary>The encoding of an integer, rounded in the context's mode.</summary>
  /// <param name="value">The integer.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The encoding.</returns>
  public FloatResult FromInteger(BigInteger value, FloatContext context) => this.Encode(ExactFloat.OfInteger(value), context);

  /// <summary>
  /// The integer an encoding rounds to in a mode, or <see langword="null"/> for a NaN or an infinity;
  /// the range of the destination is the caller's range policy.
  /// </summary>
  /// <param name="a">The operand.</param>
  /// <param name="mode">The rounding mode.</param>
  /// <param name="flags"><see cref="FloatFlags.Inexact"/> when the integer differs from the value.</param>
  /// <returns>The integer.</returns>
  public BigInteger? ToInteger(UInt128 a, RoundingMode mode, out FloatFlags flags) => FloatConversions.ToInteger(this.Decode(a), mode, out flags);

  /// <summary>The integer square root, <c>floor(sqrt(n))</c>, of a non-negative integer (Newton's iteration).</summary>
  /// <param name="n">The integer.</param>
  /// <returns>The root.</returns>
  public static BigInteger IntegerSquareRoot(BigInteger n) {
    if (n.Sign < 0)
      throw new ArgumentOutOfRangeException(nameof(n), n, "the radicand is negative");
    if (n < 2)
      return n;

    var x = BigInteger.One << (int)((n.GetBitLength() + 1) / 2);
    while (true) {
      var y = (x + n / x) >> 1;
      if (y >= x)
        return x;
      x = y;
    }
  }

}

/// <summary>Conversions between the formats and the integers: one decoding, one rounding.</summary>
public static class FloatConversions {

  /// <summary>Converts an encoding of one format into another: the exact value rounded once; a signalling NaN raises <see cref="FloatFlags.Invalid"/>.</summary>
  /// <param name="from">The source format.</param>
  /// <param name="bits">The source encoding.</param>
  /// <param name="to">The destination format.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The destination encoding.</returns>
  public static FloatResult Convert(IFloatFormat from, UInt128 bits, IFloatFormat to, FloatContext context) {
    ArgumentNullException.ThrowIfNull(from);
    ArgumentNullException.ThrowIfNull(to);
    if (to is IConvertingFloatFormat target && target.ConvertFrom(from, bits, context) is { } into)
      return into;
    if (from is IConvertingFloatFormat source && source.ConvertTo(bits, to, context) is { } outOf)
      return outOf;
    var value = from.Decode(bits);
    var result = to.Encode(value with { Signaling = false }, context);
    return value.IsNaN && value.Signaling ? result with { Flags = result.Flags | FloatFlags.Invalid } : result;
  }

  /// <summary>The integer a value rounds to in a mode, or <see langword="null"/> for a NaN or an infinity.</summary>
  /// <param name="value">The value.</param>
  /// <param name="mode">The rounding mode.</param>
  /// <param name="flags"><see cref="FloatFlags.Inexact"/> when the integer differs from the value.</param>
  /// <returns>The integer.</returns>
  public static BigInteger? ToInteger(ExactFloat value, RoundingMode mode, out FloatFlags flags) {
    flags = FloatFlags.None;
    switch (value.Kind) {
      case FloatKind.NaN or FloatKind.Infinity:
        return null;
      case FloatKind.Zero:
        return BigInteger.Zero;
    }

    var (numerator, denominator) = value.Fraction();
    var magnitude = ExactRounding.ToInteger(value.Negative, numerator, denominator, mode, out var inexact);
    if (inexact)
      flags = FloatFlags.Inexact;
    return value.Negative ? -magnitude : magnitude;
  }

}
