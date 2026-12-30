using System;
using System.Collections.Immutable;

namespace Polypiler.Core.Backends.Mos6502.Assembly;

/// <summary>The bytes of one segment.</summary>
/// <param name="Name">The segment's name.</param>
/// <param name="Bytes">Its bytes in item order.</param>
/// <param name="Origin">The address of its first byte when an origin placed it there, otherwise <see langword="null"/> (placed by the linker).</param>
public sealed record SegmentBytes(string Name, ImmutableArray<byte> Bytes, ushort? Origin) {

  /// <inheritdoc/>
  public bool Equals(SegmentBytes? other) => other is not null && this.Name == other.Name && this.Origin == other.Origin && this.Bytes.AsSpan().SequenceEqual(other.Bytes.AsSpan());

  /// <inheritdoc/>
  public override int GetHashCode() => System.HashCode.Combine(this.Name, this.Bytes.Length, this.Origin);

}

/// <summary>How a fixup patches its bytes.</summary>
public enum FixupKind {

  /// <summary>A little-endian word.</summary>
  Word,

  /// <summary>The low byte of the address.</summary>
  Low,

  /// <summary>The high byte of the address.</summary>
  High,

  /// <summary>A page-zero address, which must be below <c>$100</c>.</summary>
  ZeroPage

}

/// <summary>A reference the assembler cannot resolve because its label's segment has no origin; the linker patches it.</summary>
/// <param name="Segment">The segment holding the bytes to patch.</param>
/// <param name="Offset">The offset of those bytes in it.</param>
/// <param name="Kind">How they are patched.</param>
/// <param name="Label">The label referenced.</param>
/// <param name="Addend">The displacement added to the label's address.</param>
public sealed record Fixup(string Segment, int Offset, FixupKind Kind, string Label, int Addend);

/// <summary>Where a label landed.</summary>
/// <param name="Segment">Its segment.</param>
/// <param name="Offset">Its offset in the segment.</param>
/// <param name="Address">Its address, when the segment has an origin before it.</param>
public sealed record LabelRef(string Segment, int Offset, ushort? Address);

/// <summary>The result of <see cref="Mos6502Assembler.Assemble"/>.</summary>
/// <param name="Segments">The bytes per segment.</param>
/// <param name="Fixups">The references left to the linker.</param>
/// <param name="Labels">The labels.</param>
public sealed record AssembledObject(ImmutableDictionary<string, SegmentBytes> Segments, ImmutableArray<Fixup> Fixups, ImmutableDictionary<string, LabelRef> Labels);
