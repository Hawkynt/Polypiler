using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Polypiler.Core.MachineSemantics;

namespace Polypiler.Core.BinaryFormats.Dos;

/// <summary>Reads a DOS MZ main executable into a passive <see cref="BinaryImage"/>.</summary>
public sealed class MzCodec : IBinaryCodec {

  private const ulong _addressSpaceSize = 0x100000;
  private const string _isa = "i8086";
  private const string _mode = "real16";

  /// <inheritdoc/>
  public string Id => "mz";

  /// <inheritdoc/>
  public bool CanRead(ReadOnlySpan<byte> prefix) => BinaryCodecRegistry.KnownFormat(prefix) == "MZ";

  /// <inheritdoc/>
  public BinaryResult<BinaryImage> Read(ReadOnlyMemory<byte> file, BinaryManifest? manifest)
    => this.Read(file, manifest, manifest?.ResolvedImagePath ?? "MZ input");

  /// <inheritdoc/>
  public BinaryResult<BinaryImage> Read(ReadOnlyMemory<byte> file, BinaryManifest? manifest, string fileName) {
    var parsed = MzReader.Read(file, fileName);
    if (!parsed.Succeeded)
      return BinaryResult<BinaryImage>.Failure(parsed.Problems);

    var executable = parsed.Value;
    var header = executable.Header;
    if (header.OverlayNumber != 0)
      return BinaryResult<BinaryImage>.Failure(Diagnostic.Create(MzDiagnostics.InvalidHeader, null,
        $"overlay number {header.OverlayNumber} is not a main executable; only overlay 0 is supported as a process image"));

    if (manifest is null)
      return ManifestProblem(null, "DOS MZ requires a manifest with 'loadAddress' for the start of the load module");
    if (manifest.Container is not null && manifest.Container != this.Id)
      return ManifestProblem(manifest, "DOS MZ manifest 'container' must be omitted or 'mz'");
    if (manifest.Isa != _isa)
      return Conflict("isa", manifest.Isa, _isa);
    if (manifest.Mode != _mode)
      return Conflict("mode", manifest.Mode, _mode);
    if (manifest.ByteOrder is ByteOrder.Big)
      return Conflict("byteOrder", "big", "little");
    if (manifest.LoadAddress is not { } loadAddress)
      return ManifestProblem(manifest, "DOS MZ requires 'loadAddress' for the start of the load module");
    if ((loadAddress & 0xf) != 0)
      return ManifestProblem(manifest, "'loadAddress' must be aligned to a DOS paragraph");

    var moduleLength = (ulong)executable.LoadModule.Length;
    if (moduleLength > _addressSpaceSize || loadAddress > _addressSpaceSize - moduleLength)
      return ManifestProblem(manifest, "the MZ load module does not fit in the 20-bit address space");

    var relativeEntry = ((ulong)header.InitialCS << 4) + header.InitialIP;
    var entryAddress = loadAddress + relativeEntry;
    if (relativeEntry >= moduleLength)
      return BinaryResult<BinaryImage>.Failure(Diagnostic.Create(BinaryDiagnostics.OutsideCode, null, "entry", BinaryDiagnostics.Hex(entryAddress)));

    var sections = ImmutableArray.CreateBuilder<ImageSection>(executable.Overlay.IsEmpty ? 1 : 2);
    sections.Add(new("mz", loadAddress, executable.LoadModule, moduleLength, Readable: true, Writable: true, Executable: true));
    if (!executable.Overlay.IsEmpty)
      sections.Add(new("overlay", 0, executable.Overlay, (ulong)executable.Overlay.Length, Readable: false, Writable: false, Executable: false) {
        Allocated = false
      });

    var moduleSpan = executable.LoadModule.Span;
    var relocations = ImmutableArray.CreateBuilder<ImageRelocation>(executable.Relocations.Length);
    foreach (var relocation in executable.Relocations) {
      var storedWord = BinaryPrimitives.ReadUInt16LittleEndian(moduleSpan.Slice(relocation.ModuleOffset, sizeof(ushort)));
      relocations.Add(new(loadAddress + (ulong)relocation.ModuleOffset, RelocationKind.SegmentBaseRelative, null, storedWord, 0));
    }

    var image = new BinaryImage(this.Id, _isa, _mode, ByteOrder.Little, sections.MoveToImmutable(), [], relocations.MoveToImmutable(), [], [entryAddress]);
    return BinaryResult<BinaryImage>.Success(image, parsed.Problems);
  }

  private static BinaryResult<BinaryImage> ManifestProblem(BinaryManifest? manifest, string reason)
    => BinaryResult<BinaryImage>.Failure(Diagnostic.Create(BinaryDiagnostics.InvalidManifest, null, manifest?.Source ?? "(none)", reason));

  private static BinaryResult<BinaryImage> Conflict(string field, string declared, string required)
    => BinaryResult<BinaryImage>.Failure(Diagnostic.Create(BinaryDiagnostics.Contradicted, null, field, declared, "the DOS MZ profile", required));

}
