using System;

namespace Polypiler.Core.MachineSemantics.Z80;

/// <summary>One decoded Z80 instruction (#1052). Two instructions are equal when their fields and their bytes are.</summary>
/// <param name="Address">The address of its first byte, a prefix where it has one.</param>
/// <param name="Bytes">Its bytes, prefixes, displacement and immediates included: 1 to 4.</param>
/// <param name="Mnemonic">The mnemonic.</param>
/// <param name="Op1">The first operand, or <see langword="null"/>.</param>
/// <param name="Op2">The second operand, or <see langword="null"/>.</param>
/// <param name="BranchTarget">For <c>JR</c> and <c>DJNZ</c>, <c>(Address + 2 + e) mod 65536</c>; otherwise <see langword="null"/>.</param>
public readonly record struct Z80Instruction(ushort Address, ReadOnlyMemory<byte> Bytes, Z80Mnemonic Mnemonic, Z80Operand? Op1, Z80Operand? Op2, ushort? BranchTarget) {

  /// <summary>Its length in bytes.</summary>
  public int Length => this.Bytes.Length;

  /// <inheritdoc/>
  public bool Equals(Z80Instruction other)
    => this.Address == other.Address && this.Bytes.Span.SequenceEqual(other.Bytes.Span) && this.Mnemonic == other.Mnemonic
      && Equals(this.Op1, other.Op1) && Equals(this.Op2, other.Op2) && this.BranchTarget == other.BranchTarget;

  /// <inheritdoc/>
  public override int GetHashCode() => HashCode.Combine(this.Address, this.Bytes.Length, this.Mnemonic, this.Op1, this.Op2);

}
