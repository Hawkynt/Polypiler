using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Core.Types.Posit;

/// <summary>
/// <c>posit&lt;n,es&gt;</c>, a posit of n bits with es exponent bits (#898): after the sign, a run-length
/// regime k, es exponent bits and the fraction with a hidden 1; the value of a positive pattern is
/// <c>2^(k · 2^es + e) · (1 + f)</c>, a negative pattern is the two's complement of its magnitude. There is
/// one zero (all bits 0) and one exceptional value, NaR (only the sign bit set), which every operation on
/// it, a division by zero, a NaN and an infinity give. Every other result is rounded once to the nearest
/// pattern, ties to the even pattern, the rounding cutting regime, exponent and fraction bits alike as
/// the Posit Standard (2022) and SoftPosit do; it never gives zero or NaR: below minpos it is minpos,
/// above maxpos maxpos. The rounding mode of an operation does not apply: posits have one rounding.
/// Posits compare as two's-complement integers, NaR below every value and equal to itself.
/// </summary>
public sealed class PositFormat : ExactArithmeticFormat {

  /// <summary>Creates the format of a width and an exponent size.</summary>
  /// <param name="spelling">The canonical spelling.</param>
  /// <param name="bits">The width n, 2..64.</param>
  /// <param name="exponentBits">The exponent size es, 0..4.</param>
  public PositFormat(string spelling, int bits, int exponentBits) : base(Describe(spelling, bits, exponentBits)) {
    this.Bits = bits;
    this.ExponentBits = exponentBits;
  }

  /// <summary>The width n.</summary>
  public int Bits { get; }

  /// <summary>The exponent size es.</summary>
  public int ExponentBits { get; }

  /// <summary>NaR, the pattern with only the sign bit set.</summary>
  public UInt128 NaR => UInt128.One << (this.Bits - 1);

  /// <summary>maxpos, the largest positive pattern.</summary>
  public UInt128 MaxPos => this.NaR - 1;

  /// <summary>minpos, the smallest positive pattern.</summary>
  public static UInt128 MinPos => UInt128.One;

  private UInt128 Mask => this.StorageMask;

  /// <inheritdoc />
  public override UInt128? CanonicalNaN => this.NaR;

  private static TypeDescriptor Describe(string spelling, int bits, int exponentBits)
    => new(new(spelling), TypeFamily.Posit, bits, Math.Max(8, (int)BitOperations.RoundUpToPowerOf2((uint)bits)), bits > 8, ComputeClass.Arithmetic,
      ImmutableDictionary<string, string>.Empty
        .Add("n", bits.ToString(CultureInfo.InvariantCulture))
        .Add("es", exponentBits.ToString(CultureInfo.InvariantCulture)));

  /// <summary>The two's complement of a pattern at the width.</summary>
  private UInt128 Complement(UInt128 bits) => (UInt128.Zero - bits) & this.Mask;

  /// <inheritdoc />
  public override ExactFloat Decode(UInt128 bits) {
    var pattern = bits & this.Mask;
    if (pattern == UInt128.Zero)
      return ExactFloat.Zero();
    if (pattern == this.NaR)
      return ExactFloat.NaN();

    var negative = (pattern & this.NaR) != UInt128.Zero;
    if (negative)
      pattern = this.Complement(pattern);

    // The regime: the run of bits equal to the one after the sign, ended by the opposite bit or the end.
    var position = this.Bits - 2;
    var first = (pattern >> position) & UInt128.One;
    var run = 0;
    while (position >= 0 && ((pattern >> position) & UInt128.One) == first) {
      ++run;
      --position;
    }

    var regime = first == UInt128.One ? run - 1 : -run;
    --position;

    // es exponent bits, those cut off by the end being 0, then the fraction.
    var exponent = 0;
    for (var i = 0; i < this.ExponentBits; ++i, --position)
      exponent = (exponent << 1) | (position >= 0 ? (int)((pattern >> position) & UInt128.One) : 0);

    var fractionBits = Math.Max(position + 1, 0);
    var fraction = fractionBits == 0 ? BigInteger.Zero : (BigInteger)(pattern & ((UInt128.One << fractionBits) - 1));
    var significand = (BigInteger.One << fractionBits) | fraction;
    return ExactFloat.Of(negative, significand, regime * (1 << this.ExponentBits) + exponent - fractionBits);
  }

  /// <inheritdoc />
  public override FloatResult Round(bool negative, BigInteger numerator, BigInteger denominator, FloatContext context) {
    var pattern = this.RoundMagnitude(numerator, denominator, out var inexact);
    return new(negative ? this.Complement(pattern) : pattern, inexact ? FloatFlags.Inexact : FloatFlags.None);
  }

  /// <summary>The pattern of the positive value <c>numerator / denominator</c>, rounded to nearest, ties to the even pattern.</summary>
  private UInt128 RoundMagnitude(BigInteger numerator, BigInteger denominator, out bool inexact) {
    var scale = ExactRounding.LeadingExponent(numerator, denominator, 2);
    var useed = 1 << this.ExponentBits;
    var regime = (int)Math.Floor(scale / (double)useed);
    var exponent = scale - regime * useed;
    var limit = this.Bits - 2;
    if (regime >= limit) {
      inexact = regime > limit || numerator != denominator * BigInteger.Pow(2, scale) || scale != limit * useed;
      return this.MaxPos;
    }

    if (regime < -limit) {
      inexact = true;
      return MinPos;
    }

    // The pattern after the sign: regime, exponent, fraction, one guard bit beyond the n - 1 kept.
    var regimeLength = regime >= 0 ? regime + 2 : 1 - regime;
    var regimeBits = regime >= 0 ? ((BigInteger.One << (regime + 1)) - 1) << 1 : BigInteger.One;
    var wanted = this.Bits;
    var fractionBits = Math.Max(wanted - regimeLength - this.ExponentBits, 0);

    // fraction = floor(value / 2^scale · 2^F) − 2^F, exactly, with what is left as the sticky bit.
    BigInteger top = numerator << fractionBits;
    BigInteger bottom = denominator;
    if (scale >= 0)
      bottom <<= scale;
    else
      top <<= -scale;
    var significand = BigInteger.DivRem(top, bottom, out var remainder);
    var sticky = !remainder.IsZero;
    var fraction = significand - (BigInteger.One << fractionBits);

    var full = (((regimeBits << this.ExponentBits) | exponent) << fractionBits) | fraction;
    var length = regimeLength + this.ExponentBits + fractionBits;
    if (length > wanted) {
      var cut = length - wanted;
      sticky |= !(full & ((BigInteger.One << cut) - 1)).IsZero;
      full >>= cut;
    }

    var kept = full >> 1;
    var guard = !full.IsEven;
    inexact = guard || sticky;
    if (guard && (sticky || !kept.IsEven))
      ++kept;

    var pattern = (UInt128)kept;
    return pattern > this.MaxPos ? this.MaxPos : pattern == UInt128.Zero ? MinPos : pattern;
  }

  /// <inheritdoc />
  protected override UInt128 EncodeZero(bool negative) => UInt128.Zero;

  /// <inheritdoc />
  protected override FloatResult EncodeInfinity(bool negative, FloatContext context) => new(this.NaR);

  /// <inheritdoc />
  protected override FloatResult EncodeNaN(ExactFloat value, FloatContext context) => new(this.NaR);

  /// <summary><c>FNeg</c>: the two's complement of the pattern; 0 and NaR are their own negation.</summary>
  /// <param name="a">The operand.</param>
  /// <returns>The negated pattern.</returns>
  public override UInt128 Negate(UInt128 a) => this.Complement(a & this.Mask);

  /// <summary><c>FAbs</c>: a negative pattern negated; NaR stays NaR.</summary>
  /// <param name="a">The operand.</param>
  /// <returns>The absolute pattern.</returns>
  public override UInt128 Abs(UInt128 a) => (a & this.NaR) != UInt128.Zero ? this.Negate(a) : a & this.Mask;

  /// <summary>Posits compare as two's-complement integers: NaR is below every value and equal to itself.</summary>
  /// <param name="a">The first operand.</param>
  /// <param name="b">The second operand.</param>
  /// <param name="flags">Nothing: comparing posits raises no exception.</param>
  /// <returns>The ordering.</returns>
  public override FloatOrdering Compare(UInt128 a, UInt128 b, out FloatFlags flags) {
    flags = FloatFlags.None;
    var order = this.Signed(a).CompareTo(this.Signed(b));
    return order < 0 ? FloatOrdering.Less : order > 0 ? FloatOrdering.Greater : FloatOrdering.Equal;
  }

  private Int128 Signed(UInt128 bits) => (Int128)((bits & this.Mask) << (128 - this.Bits)) >> (128 - this.Bits);

}
