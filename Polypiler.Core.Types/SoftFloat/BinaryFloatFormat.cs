using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;

namespace Polypiler.Core.Types.SoftFloat;

/// <summary>
/// An IEEE 754 binary interchange format of any width (IEEE 754-2019 §3.4), and the x87 layout with an
/// explicit integer bit: sign, biased exponent, significand; subnormals, signed zeros, infinities and
/// NaNs whose top fraction bit says quiet. The codec and the rounding follow Berkeley SoftFloat 3's
/// <c>softfloat_roundPackTo*</c> and its <c>8086-SSE</c> specialization (see THIRD-PARTY-NOTICE.SoftFloat.txt),
/// generalized over the exponent and fraction widths so that one class serves every binary width.
/// </summary>
public class BinaryFloatFormat : ExactArithmeticFormat {

  private readonly UInt128 _canonicalNaN;

  /// <summary>Creates a binary format.</summary>
  /// <param name="descriptor">The registered type; its storage bits must be those of the layout.</param>
  /// <param name="exponentBits">The width of the exponent field.</param>
  /// <param name="fractionBits">The width of the trailing significand field, the integer bit excluded.</param>
  /// <param name="explicitIntegerBit">Whether the integer bit is stored, as in the x87 double-extended format.</param>
  /// <param name="canonicalNaN">The canonical quiet NaN; by default the positive one with only the quiet bit set.</param>
  /// <param name="tininessAfterRounding">Whether underflow is detected after rounding (x86, the default) or before.</param>
  /// <exception cref="ArgumentException">The storage bits of the descriptor are not those of the layout.</exception>
  public BinaryFloatFormat(TypeDescriptor descriptor, int exponentBits, int fractionBits, bool explicitIntegerBit = false, UInt128? canonicalNaN = null, bool tininessAfterRounding = true)
    : base(descriptor) {
    ArgumentOutOfRangeException.ThrowIfLessThan(exponentBits, 2);
    ArgumentOutOfRangeException.ThrowIfLessThan(fractionBits, 1);
    this.ExponentBits = exponentBits;
    this.FractionBits = fractionBits;
    this.ExplicitIntegerBit = explicitIntegerBit;
    this.TininessAfterRounding = tininessAfterRounding;
    if (descriptor.StorageBits != 1 + exponentBits + this.SignificandFieldBits)
      throw new ArgumentException($"{descriptor.Id} stores {descriptor.StorageBits} bits, the layout {1 + exponentBits + this.SignificandFieldBits}", nameof(descriptor));
    this._canonicalNaN = canonicalNaN ?? this.ExponentField(this.MaxBiasedExponent) | this.IntegerBit | (UInt128.One << (fractionBits - 1));
  }

  /// <summary>The width of the exponent field.</summary>
  public int ExponentBits { get; }

  /// <summary>The width of the trailing significand field, the integer bit excluded.</summary>
  public int FractionBits { get; }

  /// <summary>Whether the integer bit is stored.</summary>
  public bool ExplicitIntegerBit { get; }

  /// <summary>Whether underflow is detected after rounding.</summary>
  public bool TininessAfterRounding { get; }

  /// <summary>The precision in bits, the integer bit included.</summary>
  public int Precision => this.FractionBits + 1;

  /// <summary>The exponent bias, <c>2^(w−1) − 1</c>.</summary>
  public int Bias => (1 << (this.ExponentBits - 1)) - 1;

  /// <summary>The largest exponent of a finite value, <c>emax</c>.</summary>
  public int MaxExponent => this.Bias;

  /// <summary>The exponent of the smallest normal value, <c>emin = 1 − emax</c>.</summary>
  public int MinExponent => 1 - this.Bias;

  /// <summary>The width of the stored significand: the fraction, and the integer bit when it is stored.</summary>
  public int SignificandFieldBits => this.FractionBits + (this.ExplicitIntegerBit ? 1 : 0);

  /// <summary>The all-ones biased exponent of the infinities and NaNs.</summary>
  protected int MaxBiasedExponent => (1 << this.ExponentBits) - 1;

  /// <summary>The stored integer bit, 0 when it is implicit.</summary>
  protected UInt128 IntegerBit => this.ExplicitIntegerBit ? UInt128.One << this.FractionBits : UInt128.Zero;

  /// <summary>The sign bit.</summary>
  protected UInt128 SignBit => UInt128.One << (this.StorageBits - 1);

  private UInt128 FractionMask => (UInt128.One << this.FractionBits) - 1;

  private UInt128 ExponentField(int biased) => (UInt128)(uint)biased << this.SignificandFieldBits;

  /// <inheritdoc />
  public override UInt128? CanonicalNaN => this._canonicalNaN;

  /// <summary>The largest finite value of a sign.</summary>
  /// <param name="negative">The sign.</param>
  /// <returns>The encoding.</returns>
  public UInt128 MaxFinite(bool negative)
    => (negative ? this.SignBit : UInt128.Zero) | this.ExponentField(this.MaxBiasedExponent - 1) | this.IntegerBit | this.FractionMask;

  /// <inheritdoc />
  public override ExactFloat Decode(UInt128 bits) {
    bits &= this.StorageMask;
    var negative = (bits & this.SignBit) != 0;
    var biased = (int)((bits >> this.SignificandFieldBits) & (uint)this.MaxBiasedExponent);
    var field = bits & ((UInt128.One << this.SignificandFieldBits) - 1);
    var fraction = field & this.FractionMask;
    if (biased == this.MaxBiasedExponent) {
      if (fraction == 0)
        return ExactFloat.Infinity(negative);
      var quietBit = UInt128.One << (this.FractionBits - 1);
      return new(FloatKind.NaN, negative, BigInteger.Zero, 0, 2, (fraction & quietBit) == 0, (BigInteger)(fraction & (quietBit - 1)), this.FractionBits - 1);
    }

    if (biased == 0)
      return ExactFloat.Of(negative, (BigInteger)field, this.MinExponent - this.FractionBits);

    var coefficient = this.ExplicitIntegerBit ? field : field | (UInt128.One << this.FractionBits);
    return ExactFloat.Of(negative, (BigInteger)coefficient, biased - this.Bias - this.FractionBits);
  }

  /// <inheritdoc />
  public override FloatResult Round(bool negative, BigInteger numerator, BigInteger denominator, FloatContext context) {
    var rounded = ExactRounding.Round(negative, numerator, denominator, 2, this.Precision, this.MinExponent - this.FractionBits, this.MaxExponent, context.Mode);
    if (rounded.Overflow)
      return this.Overflow(negative, context);

    var flags = rounded.Inexact ? FloatFlags.Inexact : FloatFlags.None;
    if (rounded.Inexact && (this.TininessAfterRounding ? rounded.TinyAfterRounding : rounded.TinyBeforeRounding))
      flags |= FloatFlags.Underflow;
    return new(this.Pack(negative, rounded.Coefficient, rounded.Exponent), flags);
  }

  /// <summary>The encoding of <c>±coefficient · 2^exponent</c>, a value the format holds exactly.</summary>
  /// <param name="negative">The sign.</param>
  /// <param name="coefficient">The coefficient, below <c>2^precision</c>.</param>
  /// <param name="exponent">The exponent of its last bit.</param>
  /// <returns>The encoding.</returns>
  protected UInt128 Pack(bool negative, BigInteger coefficient, int exponent) {
    var sign = negative ? this.SignBit : UInt128.Zero;
    if (coefficient.IsZero)
      return sign;
    var significand = (UInt128)coefficient;
    if (significand < (UInt128.One << this.FractionBits))
      return sign | significand;
    var biased = exponent + this.FractionBits + this.Bias;
    return sign | this.ExponentField(biased) | (this.ExplicitIntegerBit ? significand : significand & this.FractionMask);
  }

  /// <summary>The result of a value beyond the largest finite one: ±∞ or the largest finite value as the mode and the range policy say.</summary>
  /// <param name="negative">The sign.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The result, flagged overflow and inexact.</returns>
  protected virtual FloatResult Overflow(bool negative, FloatContext context) {
    const FloatFlags flags = FloatFlags.Overflow | FloatFlags.Inexact;
    switch (context.Range.Kind) {
      case RangePolicyKind.Trap:
        return new(UInt128.Zero, flags, context.Range.Label);
      case RangePolicyKind.Saturate or RangePolicyKind.Clamp:
        return new(this.MaxFinite(negative), flags);
    }

    var toInfinity = context.Mode switch {
      RoundingMode.TowardZero => false,
      RoundingMode.Up => !negative,
      RoundingMode.Down => negative,
      _ => true
    };
    return new(toInfinity ? this.Infinity(negative) : this.MaxFinite(negative), flags);
  }

  /// <summary>The encoding of an infinity.</summary>
  /// <param name="negative">The sign.</param>
  /// <returns>The encoding.</returns>
  public UInt128 Infinity(bool negative) => (negative ? this.SignBit : UInt128.Zero) | this.ExponentField(this.MaxBiasedExponent) | this.IntegerBit;

  /// <inheritdoc />
  protected override UInt128 EncodeZero(bool negative) => negative ? this.SignBit : UInt128.Zero;

  /// <inheritdoc />
  /// <remarks>An infinity has an image in the format, so the range policy leaves it alone.</remarks>
  protected override FloatResult EncodeInfinity(bool negative, FloatContext context) => new(this.Infinity(negative));

  /// <inheritdoc />
  protected override FloatResult EncodeNaN(ExactFloat value, FloatContext context) {
    var flags = value.Signaling ? FloatFlags.Invalid : FloatFlags.None;
    if (context.Nan == NanPolicy.Canonical)
      return new(this._canonicalNaN, flags);

    var payloadBits = this.FractionBits - 1;
    var payload = value.PayloadBits >= payloadBits ? value.Payload >> (value.PayloadBits - payloadBits) : value.Payload << (payloadBits - value.PayloadBits);
    var bits = (value.Negative ? this.SignBit : UInt128.Zero) | this.ExponentField(this.MaxBiasedExponent) | this.IntegerBit
      | (UInt128.One << payloadBits) | (UInt128)payload;
    return new(bits, flags);
  }

  /// <summary>The descriptor of a binary floating-point type.</summary>
  /// <param name="spelling">The canonical spelling.</param>
  /// <param name="storageBits">The storage bits.</param>
  /// <param name="alignmentBits">The alignment, a power of two.</param>
  /// <param name="compute">What operations may do with it.</param>
  /// <param name="family">The family; <see cref="TypeFamily.BinaryFloat"/> by default.</param>
  /// <param name="exponentBits">The width of the exponent field, recorded as the parameter <c>exponent</c>.</param>
  /// <param name="fractionBits">The width of the fraction field, recorded as the parameter <c>fraction</c>.</param>
  /// <returns>The descriptor.</returns>
  public static TypeDescriptor Describe(string spelling, int storageBits, int alignmentBits, ComputeClass compute, int exponentBits, int fractionBits, TypeFamily family = TypeFamily.BinaryFloat)
    => new(new(spelling), family, storageBits, alignmentBits, storageBits > 8, compute,
      ImmutableDictionary<string, string>.Empty
        .Add("exponent", exponentBits.ToString(CultureInfo.InvariantCulture))
        .Add("fraction", fractionBits.ToString(CultureInfo.InvariantCulture)));

}
