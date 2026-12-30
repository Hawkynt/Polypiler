using System;
using System.Collections.Immutable;
using System.Numerics;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Core.Types.Legacy;

/// <summary>
/// A storage-only float format of a legacy machine without NaN, infinity and negative zero (#896): its
/// encodings decode exactly, and a value is encoded normalized and rounded once in the context's mode.
/// A value without an image - a NaN, an infinity, a magnitude above the largest finite one - follows
/// the range policy: <c>sat</c> and <c>clamp</c> give the largest finite value of the sign (a NaN still
/// traps <c>InvalidOperation</c>), <c>trap &lt;label&gt;</c> raises the label, and with no policy written
/// it traps <c>Overflow</c>, so that odd data fails loudly. A magnitude below the smallest normalized one
/// becomes zero, flagged underflow.
/// </summary>
public abstract class LegacyFloatFormat : ICheckedFloatFormat {

  /// <summary>The label of the trap of a value without an image when no policy names one.</summary>
  public const string OverflowTrap = "Overflow";

  /// <summary>The label of the trap of an encoding that is no value.</summary>
  public const string InvalidOperationTrap = "InvalidOperation";

  /// <summary>Creates the format of a descriptor.</summary>
  /// <param name="descriptor">The registered type.</param>
  protected LegacyFloatFormat(TypeDescriptor descriptor) => this.Descriptor = descriptor;

  /// <inheritdoc />
  public TypeDescriptor Descriptor { get; }

  /// <inheritdoc />
  public int StorageBits => this.Descriptor.StorageBits;

  /// <inheritdoc />
  public UInt128? CanonicalNaN => null;

  /// <summary>The radix of the coefficient.</summary>
  protected abstract int Radix { get; }

  /// <summary>The digits of the coefficient in <see cref="Radix"/>.</summary>
  protected abstract int Precision { get; }

  /// <summary>The exponent of the leading digit of the smallest normalized value.</summary>
  protected abstract int MinLeadingExponent { get; }

  /// <summary>The exponent of the leading digit of the largest value.</summary>
  protected abstract int MaxLeadingExponent { get; }

  /// <inheritdoc />
  public abstract ExactFloat Decode(UInt128 bits);

  /// <summary>The encoding of <c>±coefficient · radix^exponent</c>, the coefficient normalized to <see cref="Precision"/> digits.</summary>
  /// <param name="negative">The sign.</param>
  /// <param name="coefficient">The coefficient, its leading digit non-zero.</param>
  /// <param name="exponent">The exponent of its last digit.</param>
  /// <returns>The encoding.</returns>
  protected abstract UInt128 Pack(bool negative, BigInteger coefficient, int exponent);

  /// <inheritdoc />
  public abstract Diagnostic? CheckConstant(UInt128 bits);

  /// <inheritdoc />
  public abstract string? OperandTrap(UInt128 bits);

  /// <summary>The largest finite value of a sign.</summary>
  /// <param name="negative">The sign.</param>
  /// <returns>The encoding.</returns>
  public UInt128 MaxFinite(bool negative)
    => this.Pack(negative, BigInteger.Pow(this.Radix, this.Precision) - 1, this.MaxLeadingExponent - this.Precision + 1);

  /// <inheritdoc />
  public FloatResult Encode(ExactFloat value, FloatContext context) => value.Kind switch {
    FloatKind.NaN => new(UInt128.Zero, FloatFlags.Invalid, context.Range.Kind == RangePolicyKind.Trap ? context.Range.Label : InvalidOperationTrap),
    FloatKind.Infinity => this.NoImage(value.Negative, context, FloatFlags.Overflow),
    FloatKind.Zero => new(UInt128.Zero),
    _ => this.RoundFinite(value, context)
  };

  private FloatResult RoundFinite(ExactFloat value, FloatContext context) {
    var (numerator, denominator) = value.Fraction();
    return this.Round(value.Negative, numerator, denominator, context);
  }

  /// <inheritdoc />
  public FloatResult Round(bool negative, BigInteger numerator, BigInteger denominator, FloatContext context) {
    var rounded = ExactRounding.Round(negative, numerator, denominator, this.Radix, this.Precision, int.MinValue, this.MaxLeadingExponent, context.Mode);
    if (rounded.Overflow)
      return this.NoImage(negative, context, FloatFlags.Overflow | FloatFlags.Inexact);

    var leading = rounded.Exponent + ExactRounding.Digits(rounded.Coefficient, this.Radix) - 1;
    if (leading < this.MinLeadingExponent)
      return new(UInt128.Zero, FloatFlags.Underflow | FloatFlags.Inexact);

    return new(this.Pack(negative, rounded.Coefficient, rounded.Exponent), rounded.Inexact ? FloatFlags.Inexact : FloatFlags.None);
  }

  /// <summary>What the range policy makes of a value above the largest finite one.</summary>
  private FloatResult NoImage(bool negative, FloatContext context, FloatFlags flags) => context.Range.Kind switch {
    RangePolicyKind.Saturate or RangePolicyKind.Clamp => new(this.MaxFinite(negative), flags),
    RangePolicyKind.Trap => new(UInt128.Zero, flags, context.Range.Label),
    _ => new(UInt128.Zero, flags, OverflowTrap)
  };

  /// <summary>The descriptor of a legacy float type: 32 bits, storage only.</summary>
  /// <param name="spelling">The spelling.</param>
  /// <param name="byteOrderSensitive">Whether its bytes follow the target's order.</param>
  /// <returns>The descriptor.</returns>
  protected static TypeDescriptor Describe(string spelling, bool byteOrderSensitive)
    => new(new(spelling), TypeFamily.LegacyFloat, 32, 32, byteOrderSensitive, ComputeClass.StorageOnly, ImmutableDictionary<string, string>.Empty);

}
