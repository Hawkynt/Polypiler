using System;
using System.Collections.Immutable;
using System.Linq;

namespace Polypiler.Core.BinaryFormats.Dos;

/// <summary>The 14 little-endian 16-bit fields of the fixed 28-byte DOS MZ header.</summary>
/// <param name="Signature">The raw signature word: <c>0x5A4D</c> (<c>MZ</c>) or <c>0x4D5A</c> (<c>ZM</c>).</param>
/// <param name="LastPageBytes">Bytes used in the last 512-byte page (<c>0</c> means a full 512-byte page).</param>
/// <param name="Pages">Total 512-byte pages in the declared executable, including any partial final page.</param>
/// <param name="RelocationCount">Number of entries in the relocation table.</param>
/// <param name="HeaderParagraphs">Header size in 16-byte paragraphs.</param>
/// <param name="MinExtraParagraphs">Minimum extra paragraphs required beyond the load module.</param>
/// <param name="MaxExtraParagraphs">Maximum extra paragraphs requested beyond the load module.</param>
/// <param name="InitialSS">Initial relative stack segment (<c>SS</c>).</param>
/// <param name="InitialSP">Initial stack pointer (<c>SP</c>).</param>
/// <param name="Checksum">Stored header checksum word.</param>
/// <param name="InitialIP">Initial instruction pointer (<c>IP</c>).</param>
/// <param name="InitialCS">Initial relative code segment (<c>CS</c>).</param>
/// <param name="RelocationTableOffset">File offset of the relocation table in bytes.</param>
/// <param name="OverlayNumber">Overlay number (<c>0</c> for a main executable).</param>
public readonly record struct MzHeader(
  ushort Signature,
  ushort LastPageBytes,
  ushort Pages,
  ushort RelocationCount,
  ushort HeaderParagraphs,
  ushort MinExtraParagraphs,
  ushort MaxExtraParagraphs,
  ushort InitialSS,
  ushort InitialSP,
  ushort Checksum,
  ushort InitialIP,
  ushort InitialCS,
  ushort RelocationTableOffset,
  ushort OverlayNumber);

/// <summary>One DOS MZ segment relocation entry pointing to a 16-bit word in the load module.</summary>
/// <param name="Segment">Segment component relative to the start of the load module.</param>
/// <param name="Offset">Offset component within <paramref name="Segment"/>.</param>
public readonly record struct MzRelocation(ushort Segment, ushort Offset) {

  /// <summary>The byte offset of the patched 16-bit word relative to the start of the load module.</summary>
  public int ModuleOffset => (this.Segment << 4) + this.Offset;

}

/// <summary>
/// A parsed DOS MZ executable whose original bytes are preserved untouched: the fixed header fields,
/// ordered relocation records, header bytes, declared load module and any trailing overlay bytes.
/// </summary>
/// <param name="Header">The 14 little-endian header fields.</param>
/// <param name="Relocations">The relocation entries in file order, including duplicates.</param>
/// <param name="HeaderBytes">The declared header slice (<c>HeaderParagraphs * 16</c> bytes).</param>
/// <param name="LoadModule">The declared load-module slice immediately following the header.</param>
/// <param name="Overlay">Any trailing bytes past the declared file extent.</param>
public sealed record MzExecutable(
  MzHeader Header,
  ImmutableArray<MzRelocation> Relocations,
  ReadOnlyMemory<byte> HeaderBytes,
  ReadOnlyMemory<byte> LoadModule,
  ReadOnlyMemory<byte> Overlay) {

  /// <inheritdoc/>
  public bool Equals(MzExecutable? other)
    => other is not null
      && this.Header == other.Header
      && this.Relocations.SequenceEqual(other.Relocations)
      && this.HeaderBytes.Span.SequenceEqual(other.HeaderBytes.Span)
      && this.LoadModule.Span.SequenceEqual(other.LoadModule.Span)
      && this.Overlay.Span.SequenceEqual(other.Overlay.Span);

  /// <inheritdoc/>
  public override int GetHashCode()
    => HashCode.Combine(this.Header, this.Relocations.Length, this.HeaderBytes.Length, this.LoadModule.Length, this.Overlay.Length);

}
