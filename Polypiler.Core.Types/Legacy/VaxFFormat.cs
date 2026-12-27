using System;
using System.Numerics;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Core.Types.Legacy;

/// <summary>
/// <c>vaxf</c>, the VAX F_floating (#896): 32 bits in PDP-11 word order. The first 16-bit word holds the
/// sign in bit 15, the exponent in bits 14–7 (excess 128 with a 0.1f significand) and the top 7 bits of
/// the fraction; the second word holds the low 16. The value is <c>(−1)^s · (1 + f / 2^23) · 2^(e − 129)</c>.
/// Exponent 0 with sign 0 is zero, whatever the fraction; exponent 0 with sign 1 is the reserved operand,
/// no value: a constant of it is refused with <c>PLY0208</c>, an operand of it traps
/// <c>InvalidOperation</c>. The IR holds a value as the 32-bit integer whose little-endian bytes are the
/// stored bytes, so 1.0 (bytes <c>80 40 00 00</c>) is <c>0x00004080</c>. Converted from FrameworkExtensions'
/// <c>VaxFloat</c> (see THIRD-PARTY-NOTICE.FrameworkExtensions.txt); normative: VAX Architecture Reference
/// Manual §2.6.
/// </summary>
public sealed class VaxFFormat : LegacyFloatFormat {

  private const int FractionBits = 23;
  private const int Bias = 129;

  /// <summary>The format.</summary>
  public static VaxFFormat Instance { get; } = new();

  private VaxFFormat() : base(Describe("vaxf", byteOrderSensitive: false)) { }

  /// <inheritdoc />
  protected override int Radix => 2;

  /// <inheritdoc />
  protected override int Precision => FractionBits + 1;

  /// <inheritdoc />
  protected override int MinLeadingExponent => 1 - Bias;

  /// <inheritdoc />
  protected override int MaxLeadingExponent => 255 - Bias;

  /// <summary>Whether an encoding is the reserved operand: exponent 0, sign 1.</summary>
  /// <param name="bits">The encoding.</param>
  /// <returns>Whether it is.</returns>
  public static bool IsReservedOperand(UInt128 bits) => (ExponentOf((uint)bits), ((uint)bits >> 15) & 1) == (0, 1u);

  private static int ExponentOf(uint raw) => (int)((raw >> 7) & 0xFF);

  /// <inheritdoc />
  public override ExactFloat Decode(UInt128 bits) {
    var raw = (uint)bits;
    var negative = ((raw >> 15) & 1) != 0;
    var exponent = ExponentOf(raw);
    if (exponent == 0)
      return negative ? ExactFloat.NaN(signaling: true) : ExactFloat.Zero();

    var fraction = ((raw & 0x7F) << 16) | (raw >> 16);
    return ExactFloat.Of(negative, (1u << FractionBits) | fraction, exponent - Bias - FractionBits);
  }

  /// <inheritdoc />
  protected override UInt128 Pack(bool negative, BigInteger coefficient, int exponent) {
    var biased = (uint)(exponent + FractionBits + Bias);
    var fraction = (uint)coefficient & ((1u << FractionBits) - 1);
    return ((negative ? 1u : 0u) << 15) | (biased << 7) | (fraction >> 16) | ((fraction & 0xFFFF) << 16);
  }

  /// <inheritdoc />
  public override Diagnostic? CheckConstant(UInt128 bits)
    => IsReservedOperand(bits) ? Diagnostic.Create(LegacyFloatDiagnostics.ReservedOperand, null, $"0x{(uint)bits:X8}") : null;

  /// <inheritdoc />
  public override string? OperandTrap(UInt128 bits) => IsReservedOperand(bits) ? InvalidOperationTrap : null;

}
