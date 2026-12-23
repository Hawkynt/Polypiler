using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Core.Types.ReducedPrecision;

/// <summary>Which encodings of a reduced-precision format are NaN.</summary>
public enum SmallFloatNan {

  /// <summary>None: every encoding is a number (OCP E2M1).</summary>
  None,

  /// <summary>IEEE 754: the largest exponent with a non-zero fraction (bf16, E5M2).</summary>
  Ieee,

  /// <summary>Only the largest exponent with an all-ones fraction, of either sign (OCP E4M3).</summary>
  AllOnes,

  /// <summary>The all-ones exponent of a format without sign and fraction (OCP E8M0).</summary>
  ExponentAllOnes

}

/// <summary>
/// The parametric codec of the reduced-precision floats (#889): sign (unless unsigned), exponent and
/// mantissa fields with a bias, with or without infinity, with the NaN encodings of
/// <see cref="SmallFloatNan"/>; the value sits in the top bits of the storage when <c>shift</c> low bits
/// are unused (TF32 in 32 bits). Every encoding decodes exactly; a value is rounded once in the
/// context's mode. Above the largest finite value the range policy decides, never the format: <c>sat</c>
/// and <c>clamp</c> give the largest finite value of the sign, <c>trap &lt;label&gt;</c> traps, and
/// <c>ieee</c> gives ±∞ where the format has it, else NaN where it has one, else the largest finite
/// value - which is what ml_dtypes does for E4M3 and E2M1. A NaN has no image in a format without NaN
/// and traps <c>InvalidOperation</c>; <c>e8m0</c>, without zero and sign, makes zero and negative values NaN
/// and the magnitudes below 2^−127 its smallest value. Arithmetic, where the descriptor allows it (bf16),
/// is <see cref="ExactArithmeticFormat"/>'s: IEEE rules at the format's precision.
/// </summary>
public sealed class SmallFloatFormat : ExactArithmeticFormat {

  /// <summary>The trap of a NaN converted into a format without NaN.</summary>
  public const string InvalidOperationTrap = "InvalidOperation";

  private readonly int _width;

  /// <summary>Creates a format.</summary>
  /// <param name="spelling">The spelling.</param>
  /// <param name="exponentBits">The exponent bits.</param>
  /// <param name="mantissaBits">The mantissa (fraction) bits.</param>
  /// <param name="bias">The exponent bias.</param>
  /// <param name="hasInfinity">Whether the largest exponent with a zero fraction is infinity.</param>
  /// <param name="nan">The NaN encodings.</param>
  /// <param name="signed">Whether there is a sign bit.</param>
  /// <param name="compute">What operations may do with a value.</param>
  /// <param name="storageBits">The storage, at least the fields' width; the fields sit in its top bits.</param>
  public SmallFloatFormat(string spelling, int exponentBits, int mantissaBits, int bias, bool hasInfinity, SmallFloatNan nan, bool signed = true,
    ComputeClass compute = ComputeClass.StorageOnly, int? storageBits = null)
    : base(Describe(spelling, exponentBits, mantissaBits, bias, hasInfinity, nan, signed, compute, storageBits)) {
    this.ExponentBits = exponentBits;
    this.MantissaBits = mantissaBits;
    this.Bias = bias;
    this.HasInfinity = hasInfinity;
    this.Nan = nan;
    this.Signed = signed;
    this._width = (signed ? 1 : 0) + exponentBits + mantissaBits;
    this.Shift = this.StorageBits - this._width;
  }

  /// <summary>The exponent bits.</summary>
  public int ExponentBits { get; }

  /// <summary>The mantissa bits.</summary>
  public int MantissaBits { get; }

  /// <summary>The exponent bias.</summary>
  public int Bias { get; }

  /// <summary>Whether the format has infinities.</summary>
  public bool HasInfinity { get; }

  /// <summary>The NaN encodings.</summary>
  public SmallFloatNan Nan { get; }

  /// <summary>Whether the format has a sign bit.</summary>
  public bool Signed { get; }

  /// <summary>The unused low bits of the storage.</summary>
  public int Shift { get; }

  /// <summary>Whether the format has zero and subnormals: every format with a mantissa does.</summary>
  public bool HasSubnormals => this.MantissaBits > 0;

  private int MaxField => (1 << this.ExponentBits) - 1;

  private UInt128 FractionMask => (UInt128.One << this.MantissaBits) - 1;

  private UInt128 Hidden => UInt128.One << this.MantissaBits;

  private int SignShift => this.ExponentBits + this.MantissaBits;

  private UInt128 SignBit => this.Signed ? UInt128.One << (this.SignShift + this.Shift) : UInt128.Zero;

  private UInt128 Place(UInt128 code) => code << this.Shift;

  private UInt128 Code(bool negative, int exponent, UInt128 fraction)
    => (negative && this.Signed ? UInt128.One << this.SignShift : UInt128.Zero) | ((UInt128)(uint)exponent << this.MantissaBits) | fraction;

  /// <inheritdoc />
  public override UInt128? CanonicalNaN => this.Nan switch {
    SmallFloatNan.None => null,
    SmallFloatNan.Ieee => this.Place(this.Code(false, this.MaxField, UInt128.One << (this.MantissaBits - 1))),
    SmallFloatNan.AllOnes => this.Place(this.Code(false, this.MaxField, this.FractionMask)),
    _ => this.Place((UInt128)(uint)this.MaxField)
  };

  /// <summary>The NaN of a sign: the canonical one with the sign bit set or not.</summary>
  private UInt128 NaNOf(bool negative) => this.CanonicalNaN!.Value | (negative ? this.SignBit : UInt128.Zero);

  /// <summary>The (exponent field, fraction) of the largest finite value.</summary>
  private (int Exponent, UInt128 Fraction) MaxFiniteFields => this.Nan switch {
    SmallFloatNan.AllOnes when !this.HasInfinity => (this.MaxField, this.FractionMask - 1),
    SmallFloatNan.None when !this.HasInfinity => (this.MaxField, this.FractionMask),
    SmallFloatNan.ExponentAllOnes => (this.MaxField - 1, UInt128.Zero),
    _ => (this.MaxField - 1, this.FractionMask)
  };

  /// <summary>The largest finite value of a sign.</summary>
  /// <param name="negative">The sign; ignored by an unsigned format.</param>
  /// <returns>The encoding.</returns>
  public UInt128 MaxFinite(bool negative) {
    var (exponent, fraction) = this.MaxFiniteFields;
    return this.Place(this.Code(negative, exponent, fraction));
  }

  /// <summary>The infinity of a sign; only for a format that has one.</summary>
  /// <param name="negative">The sign.</param>
  /// <returns>The encoding.</returns>
  public UInt128 Infinity(bool negative) => this.Place(this.Code(negative, this.MaxField, UInt128.Zero));

  /// <inheritdoc />
  public override ExactFloat Decode(UInt128 bits) {
    var code = (bits & this.StorageMask) >> this.Shift;
    var negative = this.Signed && ((code >> this.SignShift) & UInt128.One) != UInt128.Zero;
    var exponent = (int)(uint)((code >> this.MantissaBits) & (uint)this.MaxField);
    var fraction = code & this.FractionMask;
    if (exponent == this.MaxField) {
      switch (this.Nan) {
        case SmallFloatNan.Ieee when fraction != UInt128.Zero:
          var quiet = UInt128.One << (this.MantissaBits - 1);
          return new(FloatKind.NaN, negative, BigInteger.Zero, 0, 2, (fraction & quiet) == UInt128.Zero, (BigInteger)(fraction & (quiet - 1)), this.MantissaBits - 1);
        case SmallFloatNan.AllOnes when fraction == this.FractionMask:
        case SmallFloatNan.ExponentAllOnes:
          return ExactFloat.NaN(negative);
      }

      if (this.HasInfinity && fraction == UInt128.Zero)
        return ExactFloat.Infinity(negative);
    }

    if (exponent == 0 && this.HasSubnormals)
      return ExactFloat.Of(negative, (BigInteger)fraction, 1 - this.Bias - this.MantissaBits);
    return ExactFloat.Of(negative, (BigInteger)(this.Hidden | fraction), exponent - this.Bias - this.MantissaBits);
  }

  /// <inheritdoc />
  public override FloatResult Round(bool negative, BigInteger numerator, BigInteger denominator, FloatContext context) {
    if (negative && !this.Signed)
      return new(this.NaNOf(false), FloatFlags.Invalid);

    var minQuantum = this.HasSubnormals ? 1 - this.Bias - this.MantissaBits : int.MinValue;
    var rounded = ExactRounding.Round(negative, numerator, denominator, 2, this.MantissaBits + 1, minQuantum, int.MaxValue, context.Mode);
    var flags = rounded.Inexact ? FloatFlags.Inexact : FloatFlags.None;
    if (rounded.Coefficient.IsZero)
      return new(this.Place(this.Code(negative, 0, UInt128.Zero)), flags | FloatFlags.Underflow);

    var top = rounded.Exponent + (int)rounded.Coefficient.GetBitLength() - 1;
    if (!this.HasSubnormals && top < -this.Bias)
      return new(this.Place(this.Code(negative, 0, UInt128.Zero)), FloatFlags.Inexact | FloatFlags.Underflow);

    var (maxExponent, maxFraction) = this.MaxFiniteFields;
    var maxTop = maxExponent - this.Bias;
    var maxCoefficient = (BigInteger)(this.Hidden | maxFraction);
    if (top > maxTop || (top == maxTop && rounded.Coefficient > maxCoefficient))
      return this.Overflow(negative, context);

    if (rounded.Inexact && rounded.TinyAfterRounding)
      flags |= FloatFlags.Underflow;
    var coefficient = (UInt128)rounded.Coefficient;
    var code = coefficient < this.Hidden
      ? this.Code(negative, 0, coefficient)
      : this.Code(negative, top + this.Bias, coefficient - this.Hidden);
    return new(this.Place(code), flags);
  }

  /// <summary>A value above the largest finite one, by the range policy.</summary>
  private FloatResult Overflow(bool negative, FloatContext context) {
    const FloatFlags flags = FloatFlags.Overflow | FloatFlags.Inexact;
    switch (context.Range.Kind) {
      case RangePolicyKind.Trap:
        return new(UInt128.Zero, flags, context.Range.Label);
      case RangePolicyKind.Saturate or RangePolicyKind.Clamp:
        return new(this.MaxFinite(negative), flags);
    }

    if (this.HasInfinity) {
      var toInfinity = context.Mode switch {
        RoundingMode.TowardZero => false,
        RoundingMode.Up => !negative,
        RoundingMode.Down => negative,
        _ => true
      };
      return new(toInfinity ? this.Infinity(negative) : this.MaxFinite(negative), flags);
    }

    return this.Nan == SmallFloatNan.None ? new(this.MaxFinite(negative), flags) : new(this.NaNOf(negative), flags);
  }

  /// <inheritdoc />
  protected override UInt128 EncodeZero(bool negative)
    => this.HasSubnormals ? this.Place(this.Code(negative, 0, UInt128.Zero)) : this.NaNOf(false);

  /// <inheritdoc />
  protected override FloatResult EncodeInfinity(bool negative, FloatContext context) {
    if (this.HasInfinity)
      return new(this.Infinity(negative));
    if (negative && !this.Signed)
      return new(this.NaNOf(false), FloatFlags.Invalid);
    return this.Overflow(negative, context) with { Flags = FloatFlags.Overflow };
  }

  /// <inheritdoc />
  protected override FloatResult EncodeNaN(ExactFloat value, FloatContext context) {
    var flags = value.Signaling ? FloatFlags.Invalid : FloatFlags.None;
    if (this.Nan == SmallFloatNan.None)
      return new(UInt128.Zero, FloatFlags.Invalid, context.Range.Kind == RangePolicyKind.Trap ? context.Range.Label : InvalidOperationTrap);
    if (this.Nan != SmallFloatNan.Ieee || context.Nan == NanPolicy.Canonical)
      return new(this.Nan == SmallFloatNan.Ieee ? this.CanonicalNaN!.Value : this.NaNOf(value.Negative), flags);

    var payloadBits = this.MantissaBits - 1;
    var payload = value.PayloadBits >= payloadBits ? value.Payload >> (value.PayloadBits - payloadBits) : value.Payload << (payloadBits - value.PayloadBits);
    return new(this.Place(this.Code(value.Negative, this.MaxField, (UInt128.One << payloadBits) | (UInt128)payload)), flags);
  }

  /// <inheritdoc />
  public override UInt128 Negate(UInt128 a) => a ^ this.SignBit;

  /// <inheritdoc />
  public override UInt128 Abs(UInt128 a) => a & ~this.SignBit & this.StorageMask;

  private static TypeDescriptor Describe(string spelling, int exponentBits, int mantissaBits, int bias, bool hasInfinity, SmallFloatNan nan, bool signed,
    ComputeClass compute, int? storageBits) {
    var width = (signed ? 1 : 0) + exponentBits + mantissaBits;
    var storage = storageBits ?? width;
    if (storage < width)
      throw new ArgumentOutOfRangeException(nameof(storageBits), storage, $"{spelling} needs {width} bits");
    return new(new(spelling), TypeFamily.ReducedPrecisionFloat, storage, storage, storage > 8, compute,
      ImmutableDictionary<string, string>.Empty
        .Add("exponentBits", exponentBits.ToString(CultureInfo.InvariantCulture))
        .Add("mantissaBits", mantissaBits.ToString(CultureInfo.InvariantCulture))
        .Add("bias", bias.ToString(CultureInfo.InvariantCulture))
        .Add("hasInfinity", hasInfinity ? "true" : "false")
        .Add("nanPatterns", nan.ToString().ToLowerInvariant()));
  }

}
