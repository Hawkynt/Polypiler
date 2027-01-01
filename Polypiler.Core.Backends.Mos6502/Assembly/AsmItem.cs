using System;
using System.Collections.Immutable;
using Polypiler.Core.MachineSemantics.Mos6502;

namespace Polypiler.Core.Backends.Mos6502.Assembly;

/// <summary>One item of a 6502 assembly program (#1019); item order is byte order within a segment.</summary>
public abstract record AsmItem;

/// <summary>
/// An instruction. A mode of the absolute group (<see cref="AddressingMode.Absolute"/>, <see cref="AddressingMode.AbsoluteX"/>,
/// <see cref="AddressingMode.AbsoluteY"/>) becomes the matching zero-page form when the operand is a number below
/// <c>$100</c> or a label of the <c>ZEROPAGE</c> segment and the instruction has that form, unless
/// <see cref="ForceAbsolute"/> is set (ca65's <c>a:</c>). A branch has <see cref="AddressingMode.Relative"/> and a
/// label as its target.
/// </summary>
/// <param name="Mnemonic">The mnemonic.</param>
/// <param name="Mode">The addressing mode.</param>
/// <param name="Operand">The operand; ignored for <see cref="AddressingMode.Implied"/> and <see cref="AddressingMode.Accumulator"/>.</param>
public sealed record Instruction(Mnemonic Mnemonic, AddressingMode Mode, Operand Operand = default) : AsmItem {

  /// <summary>Keeps an absolute mode absolute even for an operand in page zero.</summary>
  public bool ForceAbsolute { get; init; }

}

/// <summary>Defines a label at the current position of the current segment.</summary>
/// <param name="Name">The name.</param>
public sealed record LabelDef(string Name) : AsmItem;

/// <summary>Data bytes, <c>.byte</c>.</summary>
/// <param name="Data">The bytes.</param>
public sealed record Bytes(ReadOnlyMemory<byte> Data) : AsmItem {

  /// <inheritdoc/>
  public bool Equals(Bytes? other) => other is not null && this.Data.Span.SequenceEqual(other.Data.Span);

  /// <inheritdoc/>
  public override int GetHashCode() => this.Data.Length;

}

/// <summary>Little-endian data words, <c>.word</c>.</summary>
/// <param name="Values">The words.</param>
public sealed record Words(ImmutableArray<Operand> Values) : AsmItem {

  /// <inheritdoc/>
  public bool Equals(Words? other) => other is not null && this.Values.AsSpan().SequenceEqual(other.Values.AsSpan());

  /// <inheritdoc/>
  public override int GetHashCode() => this.Values.Length;

}

/// <summary>Zero-filled storage, <c>.res n</c>.</summary>
/// <param name="Count">The byte count, 0 or more.</param>
public sealed record Reserve(int Count) : AsmItem;

/// <summary>Switches to a segment, <c>.segment "NAME"</c>; the program starts in <c>CODE</c>.</summary>
/// <param name="Name">The segment's name.</param>
public sealed record Segment(string Name) : AsmItem;

/// <summary>Places the next byte of the current segment at an address, <c>.org</c>; labels after it have known addresses.</summary>
/// <param name="Address">The address.</param>
public sealed record Origin(ushort Address) : AsmItem;
