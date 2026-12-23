namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>One decoded NMOS 6502 instruction (#1018).</summary>
/// <param name="Address">The address of its opcode byte.</param>
/// <param name="Opcode">The opcode byte.</param>
/// <param name="Mnemonic">The mnemonic.</param>
/// <param name="Mode">The addressing mode.</param>
/// <param name="Operand">
/// The immediate byte, the page-zero address (0–255) or the 16-bit address; for <see cref="AddressingMode.Relative"/>
/// the raw offset byte; 0 for <see cref="AddressingMode.Implied"/> and <see cref="AddressingMode.Accumulator"/>.
/// </param>
/// <param name="Length">Its length in bytes, 1 to 3.</param>
/// <param name="BranchTarget">For a branch, <c>(Address + 2 + (sbyte)Operand) mod 65536</c>; otherwise <see langword="null"/>.</param>
public readonly record struct Mos6502Instruction(ushort Address, byte Opcode, Mnemonic Mnemonic, AddressingMode Mode, ushort Operand, byte Length, ushort? BranchTarget);
