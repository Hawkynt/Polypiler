using System;
using System.Collections.Immutable;

namespace Polypiler.Core.Frontends.Elf;

/// <summary>
/// The protected32 x86 decoder the i386 route of the ELF frontend uses (#1654). The frontend does not decode x86 itself:
/// the CLI composes it with the x86 decoder of #932 through an adapter, since frontends of one layer do not reference
/// each other.
/// </summary>
public interface IProtected32Decoder {

  /// <summary>Decodes the first instruction of the bytes.</summary>
  /// <param name="bytes">The bytes from the instruction to the end of its function symbol.</param>
  /// <param name="address">The address of the first byte.</param>
  /// <returns>The instruction, or the decoder's diagnostics for invalid or truncated bytes.</returns>
  Protected32Decode Decode(ReadOnlySpan<byte> bytes, ulong address);

}

/// <summary>The result of <see cref="IProtected32Decoder.Decode"/>.</summary>
/// <param name="Instruction">The instruction, or <see langword="null"/> when the bytes are none.</param>
/// <param name="Diagnostics">The decoder's diagnostics.</param>
public sealed record Protected32Decode(Protected32Instruction? Instruction, ImmutableArray<Diagnostic> Diagnostics);

/// <summary>One decoded protected32 instruction, in the operand model of the x86 decoder.</summary>
/// <param name="Address">Its address.</param>
/// <param name="Length">Its length in bytes.</param>
/// <param name="Mnemonic">The lower-case mnemonic: <c>mov</c>, <c>add</c>, <c>call</c>.</param>
/// <param name="Operands">The operands, destination first.</param>
/// <param name="Prefixed">Whether it carries a legacy prefix (lock, repeat, segment, operand or address size).</param>
public sealed record Protected32Instruction(ulong Address, int Length, string Mnemonic, ImmutableArray<NativeOperand> Operands, bool Prefixed) {

  /// <inheritdoc/>
  public bool Equals(Protected32Instruction? other) => other is not null && this.Address == other.Address && this.Length == other.Length
    && this.Mnemonic == other.Mnemonic && this.Operands.AsSpan().SequenceEqual(other.Operands.AsSpan()) && this.Prefixed == other.Prefixed;

  /// <inheritdoc/>
  public override int GetHashCode() => HashCode.Combine(this.Address, this.Length, this.Mnemonic, this.Operands.Length, this.Prefixed);

}

/// <summary>An operand of a <see cref="Protected32Instruction"/>.</summary>
public abstract record NativeOperand {

  private NativeOperand() { }

  /// <summary>A register by its lower-case name, <c>eax</c>, and width.</summary>
  public sealed record Register(string Name, int Bits) : NativeOperand;

  /// <summary>An effective address and the width accessed.</summary>
  public sealed record Memory(string? Base, string? Index, int Scale, long Displacement, string? Segment, int Bits) : NativeOperand;

  /// <summary>An immediate after sign extension to its effective width.</summary>
  public sealed record Immediate(ulong Value, int Bits) : NativeOperand;

  /// <summary>A direct branch target.</summary>
  public sealed record Relative(ulong Target) : NativeOperand;

  /// <summary>Any other operand (a far pointer); the scalar profile refuses it.</summary>
  public sealed record Other(string Text) : NativeOperand;

}
