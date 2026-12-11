namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>One decoded 6502 instruction: NMOS (#1018) or of a 65C02 variant (#1029).</summary>
/// <param name="Address">The address of its opcode byte.</param>
/// <param name="Opcode">The opcode byte.</param>
/// <param name="Mnemonic">The mnemonic.</param>
/// <param name="Mode">The addressing mode.</param>
/// <param name="Operand">
/// The immediate byte, the page-zero address (0–255) or the 16-bit address; for <see cref="AddressingMode.Relative"/>
/// the raw offset byte; for <see cref="AddressingMode.ZeroPageRelative"/> the page-zero address; 0 for <see cref="AddressingMode.Implied"/> and <see cref="AddressingMode.Accumulator"/>.
/// </param>
/// <param name="Length">Its length in bytes, 1 to 3.</param>
/// <param name="BranchTarget">
/// For a branch, <c>(Address + 2 + (sbyte)offset) mod 65536</c>; for a bit branch (<see cref="AddressingMode.ZeroPageRelative"/>)
/// <c>(Address + 3 + (sbyte)offset) mod 65536</c>; otherwise <see langword="null"/>.
/// </param>
public readonly record struct Mos6502Instruction(ushort Address, byte Opcode, Mnemonic Mnemonic, AddressingMode Mode, ushort Operand, byte Length, ushort? BranchTarget) {

  /// <summary>The bit number 0 to 7 of <c>RMB</c>, <c>SMB</c>, <c>BBR</c> and <c>BBS</c>; otherwise <see langword="null"/>.</summary>
  public byte? BitIndex { get; init; }

  /// <summary>Whether the opcode is one a 65C02 data sheet reserves, executed as a <c>NOP</c> of its defined length.</summary>
  public bool Reserved { get; init; }

}
