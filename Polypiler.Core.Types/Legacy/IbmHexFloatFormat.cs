using System;
using System.Numerics;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Core.Types.Legacy;

/// <summary>
/// <c>ibm32</c>, the IBM System/360 hexadecimal float (#896): sign 1, exponent 7 in excess 64 of radix
/// 16, fraction 24 without a hidden bit; the value is <c>(−1)^s · (f / 2^24) · 16^(e − 64)</c>. Any
/// encoding decodes by that formula, an unnormalized one included; a value encodes with its leading hex
/// digit non-zero, so that between 21 and 24 significant bits survive. A zero fraction is zero whatever
/// the sign and the exponent. Converted from FrameworkExtensions' <c>IbmFloat32</c> (see
/// THIRD-PARTY-NOTICE.FrameworkExtensions.txt); normative: IBM System/360 Principles of Operation
/// (A22-6821), "Floating-Point Arithmetic".
/// </summary>
public sealed class IbmHexFloatFormat : LegacyFloatFormat {

  private const int FractionBits = 24;
  private const int ExcessExponent = 64;
  private const uint FractionMask = (1u << FractionBits) - 1;

  /// <summary>The format.</summary>
  public static IbmHexFloatFormat Instance { get; } = new();

  private IbmHexFloatFormat() : base(Describe("ibm32", byteOrderSensitive: true)) { }

  /// <inheritdoc />
  protected override int Radix => 16;

  /// <inheritdoc />
  protected override int Precision => 6;

  /// <inheritdoc />
  protected override int MinLeadingExponent => -ExcessExponent - 1;

  /// <inheritdoc />
  protected override int MaxLeadingExponent => 127 - ExcessExponent - 1;

  /// <inheritdoc />
  public override ExactFloat Decode(UInt128 bits) {
    var raw = (uint)bits;
    var fraction = raw & FractionMask;
    if (fraction == 0)
      return ExactFloat.Zero();

    var exponent = (int)((raw >> FractionBits) & 0x7F);
    return ExactFloat.Of((raw >> 31) != 0, fraction, 4 * (exponent - ExcessExponent) - FractionBits);
  }

  /// <inheritdoc />
  protected override UInt128 Pack(bool negative, BigInteger coefficient, int exponent) {
    // The coefficient holds six hex digits; its last digit has the exponent of 16^(e − 64 − 6).
    var biased = exponent + ExcessExponent + this.Precision;
    return ((negative ? 1u : 0u) << 31) | ((uint)biased << FractionBits) | (uint)coefficient;
  }

  /// <inheritdoc />
  public override Diagnostic? CheckConstant(UInt128 bits) => null;

  /// <inheritdoc />
  public override string? OperandTrap(UInt128 bits) => null;

}
