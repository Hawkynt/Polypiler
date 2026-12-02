using System;
using Polypiler.Core.MachineSemantics;

namespace Polypiler.Core.BinaryFormats;

/// <summary>Reads a DOS COM file at the explicit linear address of PSP:0100h.</summary>
public sealed class ComCodec : IBinaryCodec {

  private const int _origin = 0x100;
  private const int _maximumFileSize = 0x10000 - _origin - sizeof(ushort);
  private const int _minimumExeHeaderSize = 26;
  private const ulong _addressSpaceSize = 0x100000;
  private const string _isa = "i8086";
  private const string _mode = "real16";

  /// <inheritdoc/>
  public string Id => "com";

  /// <inheritdoc/>
  public bool CanRead(ReadOnlySpan<byte> prefix) => false;

  /// <inheritdoc/>
  public BinaryResult<BinaryImage> Read(ReadOnlyMemory<byte> file, BinaryManifest? manifest) {
    if (manifest is null || manifest.Container != this.Id)
      return ManifestProblem(manifest, "DOS COM requires an explicit manifest with 'container' set to 'com'");
    if (manifest.Isa != _isa)
      return Conflict("isa", manifest.Isa, _isa);
    if (manifest.Mode != _mode)
      return Conflict("mode", manifest.Mode, _mode);
    if (manifest.ByteOrder is ByteOrder.Big)
      return Conflict("byteOrder", "big", "little");
    if (manifest.LoadAddress is not { } entry)
      return ManifestProblem(manifest, "DOS COM requires 'loadAddress' for PSP:0100h");
    if (entry < _origin)
      return ManifestProblem(manifest, "'loadAddress' leaves no room for the PSP before offset 0100h");
    if ((entry & 0xf) != 0)
      return ManifestProblem(manifest, "'loadAddress' must be aligned to a DOS paragraph");

    if (file.Length is 0 or > _maximumFileSize)
      return InvalidImage($"image is {file.Length} bytes. This profile accepts 1 to {_maximumFileSize} bytes.");
    if (file.Length >= _minimumExeHeaderSize && (file.Span.StartsWith("MZ"u8) || file.Span.StartsWith("ZM"u8)))
      return InvalidImage("a DOS EXE signature occupies a complete loader header");

    if (entry > _addressSpaceSize - (ulong)file.Length)
      return ManifestProblem(manifest, "the COM image does not fit in the 20-bit address space");

    var section = new ImageSection("com", entry, file, (ulong)file.Length, Readable: true, Writable: true, Executable: true);
    return BinaryResult<BinaryImage>.Success(new(this.Id, _isa, _mode, ByteOrder.Little, [section], [], [], [], [entry]));
  }

  private static BinaryResult<BinaryImage> InvalidImage(string reason)
    => BinaryResult<BinaryImage>.Failure(Diagnostic.Create(BinaryDiagnostics.InvalidCom, null, reason));

  private static BinaryResult<BinaryImage> ManifestProblem(BinaryManifest? manifest, string reason)
    => BinaryResult<BinaryImage>.Failure(Diagnostic.Create(BinaryDiagnostics.InvalidManifest, null, manifest?.Source ?? "(none)", reason));

  private static BinaryResult<BinaryImage> Conflict(string field, string declared, string required)
    => BinaryResult<BinaryImage>.Failure(Diagnostic.Create(BinaryDiagnostics.Contradicted, null, field, declared, "the DOS COM profile", required));

}
