using System;
using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Core.MachineSemantics.Profiles;
using Polypiler.Core.MachineSemantics.Regions;

namespace Polypiler.Core.BinaryFormats.Mos6502;

/// <summary>A run of image bytes at consecutive addresses.</summary>
/// <param name="Start">The address of the first byte.</param>
/// <param name="Bytes">The bytes, at least one.</param>
/// <param name="Source">The file they came from.</param>
public sealed record ImageSegment(ushort Start, ReadOnlyMemory<byte> Bytes, SourceArtifact Source) {

  /// <summary>The address of the last byte.</summary>
  public ushort End => (ushort)(this.Start + this.Bytes.Length - 1);

  /// <summary>Whether the segment has a byte at an address.</summary>
  /// <param name="address">The address.</param>
  /// <returns><see langword="true"/> when it has.</returns>
  public bool Contains(ulong address) => address >= this.Start && address <= this.End;

}

/// <summary>
/// The bytes of a 6502 image at their addresses under a machine profile (#1024). An address no segment
/// covers has no byte: it is not in the image, never zero.
/// </summary>
/// <param name="Profile">The profile the image was loaded under.</param>
/// <param name="Segments">The segments in address order; they do not overlap.</param>
public sealed record MachineImage(MachineProfile Profile, ImmutableArray<ImageSegment> Segments) : IMachineCodeSource {

  /// <summary>The source text of an address where a listing gave one, its white space collapsed.</summary>
  public ImmutableDictionary<ushort, string> SourceText { get; init; } = ImmutableDictionary<ushort, string>.Empty;

  /// <summary>The byte at an address, or <see langword="null"/> when no segment has one.</summary>
  /// <param name="address">The address.</param>
  public byte? this[ushort address] => this.ByteAt(address);

  /// <inheritdoc/>
  public byte? ByteAt(ulong address)
    => this.Segments.FirstOrDefault(segment => segment.Contains(address)) is { } segment ? segment.Bytes.Span[(int)(address - segment.Start)] : null;

  /// <summary>The source text a listing gave for an address, or <see langword="null"/>.</summary>
  /// <param name="address">The address.</param>
  /// <returns>The text.</returns>
  public string? SourceTextAt(ushort address) => this.SourceText.TryGetValue(address, out var text) ? text : null;

  /// <summary>
  /// The profile's address map with the executability this image decides: a RAM region whose document does
  /// not state <c>executable</c> is executable exactly when the image has bytes in it.
  /// </summary>
  public IAddressMap AddressMap
    => new AddressMap(this.Profile.Regions.Select(region => this.Profile.UnstatedExecutable.Contains(region.Name)
      ? region with { Executable = this.Segments.Any(segment => segment.Start <= region.End && segment.End >= region.Start) }
      : region), 16, this.Profile.Cpu);

}
