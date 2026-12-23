using System.Collections.Immutable;

namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>The six flags of the 6502 that the status byte carries; B and bit 5 are no flags of the CPU.</summary>
/// <param name="N">Negative, bit 7.</param>
/// <param name="V">Overflow, bit 6.</param>
/// <param name="D">Decimal mode, bit 3.</param>
/// <param name="I">Interrupt disable, bit 2.</param>
/// <param name="Z">Zero, bit 1.</param>
/// <param name="C">Carry, bit 0.</param>
public readonly record struct StatusFlags(bool N, bool V, bool D, bool I, bool Z, bool C);

/// <summary>
/// The status byte <c>N V 1 B D I Z C</c> as <c>PHP</c> and <c>BRK</c> push it and <c>PLP</c> and
/// <c>RTI</c> pull it (MCS6500 Microcomputer Family Programming Manual, 1976): bit 5 always reads 1, bit 4
/// says whether software (<c>PHP</c>, <c>BRK</c>) or a hardware interrupt pushed it, and a pull ignores both.
/// </summary>
public static class StatusByte {

  /// <summary>The flags of the profile <c>mos6502</c> by the bit that carries them, from bit 7 down.</summary>
  public static ImmutableArray<(string Flag, int Bit)> Bits { get; } = [
    (Mos6502Semantics.N, 7), (Mos6502Semantics.V, 6), (Mos6502Semantics.D, 3), (Mos6502Semantics.I, 2), (Mos6502Semantics.Z, 1), (Mos6502Semantics.C, 0)
  ];

  /// <summary>The byte that carries the flags: bit 5 set, bit 4 the break bit.</summary>
  /// <param name="flags">The flags.</param>
  /// <param name="breakBit">Whether bit 4 is set, as <c>PHP</c> and <c>BRK</c> push it.</param>
  /// <returns>The byte.</returns>
  public static byte Pack(StatusFlags flags, bool breakBit)
    => (byte)(0x20 | (breakBit ? 0x10 : 0) | (flags.N ? 0x80 : 0) | (flags.V ? 0x40 : 0) | (flags.D ? 0x08 : 0)
      | (flags.I ? 0x04 : 0) | (flags.Z ? 0x02 : 0) | (flags.C ? 0x01 : 0));

  /// <summary>The flags a status byte carries; bits 4 and 5 are ignored.</summary>
  /// <param name="status">The byte.</param>
  /// <returns>The flags.</returns>
  public static StatusFlags Unpack(byte status)
    => new((status & 0x80) != 0, (status & 0x40) != 0, (status & 0x08) != 0, (status & 0x04) != 0, (status & 0x02) != 0, (status & 0x01) != 0);

}
