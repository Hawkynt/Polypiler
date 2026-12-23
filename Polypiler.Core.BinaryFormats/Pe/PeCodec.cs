using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using Polypiler.Core.MachineSemantics;

namespace Polypiler.Core.BinaryFormats.Pe;

/// <summary>Reads native Windows PE images and standard x86/x64 COFF objects.</summary>
public sealed class PeCodec : IBinaryCodec {

  private static readonly Guid _bigObjectClass = new("D1BAA1C7-BAEE-4BA9-AF20-FAF66AA4DCB8");

  /// <inheritdoc/>
  public string Id => "pe";

  /// <inheritdoc/>
  public bool RequiresFileForDetection => true;

  /// <inheritdoc/>
  public bool CanRead(ReadOnlySpan<byte> prefix)
    => BinaryCodecRegistry.KnownFormat(prefix) == "PE" || IsBigObject(prefix) || CoffObject.CanRead(prefix);

  /// <inheritdoc/>
  public BinaryResult<BinaryImage> Read(ReadOnlyMemory<byte> file, BinaryManifest? manifest)
    => this.Read(file, manifest, manifest?.ResolvedImagePath ?? "PE/COFF input");

  /// <inheritdoc/>
  public BinaryResult<BinaryImage> Read(ReadOnlyMemory<byte> file, BinaryManifest? manifest, string fileName) {
    var bytes = file.Span;
    var image = bytes.StartsWith("MZ"u8);
    if (IsBigObject(bytes))
      return Unsupported("object format", "bigobj");

    var coffOffset = image ? CoffOffset(bytes) : 0;
    if (coffOffset < 0)
      return Incomplete(fileName, "missing or out-of-file PE signature");
    if (!PeBytes.Fits(bytes.Length, (uint)coffOffset, PeBytes.CoffHeaderSize))
      return Incomplete(fileName, "truncated COFF file header");

    var machine = PeBytes.U16(bytes, coffOffset);
    var (isa, mode, wide) = machine switch {
      0x14c => ("x86", "protected32", false),
      0x8664 => ("x64", "long64", true),
      0x1c4 when image => ("arm32", "thumb", false),
      0xaa64 when image => ("aarch64", "a64", true),
      _ => (null, null, false)
    };
    if (isa is null)
      return Unsupported("machine", $"0x{machine:X4}");

    var sections = PeBytes.U16(bytes, coffOffset + 2);
    var optionalSize = PeBytes.U16(bytes, coffOffset + 16);
    var optional = coffOffset + PeBytes.CoffHeaderSize;
    if (!PeBytes.Fits(bytes.Length, (uint)optional, (ulong)optionalSize + (ulong)sections * PeBytes.SectionHeaderSize))
      return Incomplete(fileName, "truncated optional header or section table");
    if (sections == 0)
      return Corrupt("the COFF header declares no sections");
    var directoryOffset = wide ? 112 : 96;
    var directories = 0u;
    if (image) {
      if (optionalSize < 2)
        return Incomplete(fileName, "missing optional header magic");
      var magic = PeBytes.U16(bytes, optional);
      if (magic != (wide ? 0x20b : 0x10b))
        return Unsupported("optional header magic for this machine", $"0x{magic:X}");
      if (optionalSize < directoryOffset)
        return Incomplete(fileName, "truncated optional header");
      directories = PeBytes.U32(bytes, optional + directoryOffset - 4);
      if (directories > (optionalSize - directoryOffset) / 8)
        return Incomplete(fileName, "truncated optional header data directories");
      if (directories > 14 && (PeBytes.U32(bytes, optional + directoryOffset + 14 * 8) != 0
          || PeBytes.U32(bytes, optional + directoryOffset + 14 * 8 + 4) != 0))
        return Unsupported("image format", "managed assembly, use the MSIL frontend (#833)");
    } else if (optionalSize != 0) {
      return Corrupt("a standard COFF object must not declare an optional header");
    }

    try {
      var input = image ? NativeHeader(bytes, optional, optionalSize, directoryOffset, directories, sections) : file.ToArray();
      using var reader = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(input));
      var headers = reader.PEHeaders;
      return image
        ? this.ReadImage(file, headers, isa, mode!, wide)
        : CoffObject.Read(file, headers, isa, mode!, this.Id);
    } catch (Exception exception) when (exception is PeCorruption or BadImageFormatException or
                                         IOException or ArgumentException or OverflowException) {
      return Corrupt(exception.Message);
    }
  }

  private BinaryResult<BinaryImage> ReadImage(ReadOnlyMemory<byte> file, PEHeaders headers, string isa, string mode, bool wide) {
    var header = headers.PEHeader ?? throw new PeCorruption("the image has no PE optional header");
    var memory = PeImageMemory.Create(file, header, headers.SectionHeaders, wide, mode == "thumb");
    var imports = PeImports.Read(memory, header.ImportTableDirectory, wide).ToBuilder();
    var exports = PeExports.Read(memory, header.ExportTableDirectory, imports);
    var warnings = ImmutableArray.CreateBuilder<Diagnostic>();
    var relocations = PeBaseRelocations.Read(memory, header.BaseRelocationTableDirectory, warnings);

    var symbols = ImmutableArray.CreateBuilder<ImageSymbol>();
    var entries = ImmutableArray.CreateBuilder<ulong>();
    var entryRva = unchecked((uint)header.AddressOfEntryPoint);
    if (entryRva != 0) {
      var address = memory.CodeAddress(entryRva);
      if (!memory.FindSection(address, 1, "entry point").Executable)
        throw new PeCorruption("entry point is outside executable sections");
      entries.Add(address);
      symbols.Add(new("entry", address, 0, SymbolKind.Function, null));
    }
    foreach (var export in exports) {
      var name = export.Name ?? $"#{export.Ordinal}";
      if (export.Forwarder is not null)
        continue;
      var section = memory.FindSection(export.Address, 1, "export address");
      symbols.Add(new(name, export.Address, 0, section.Executable ? SymbolKind.Function : SymbolKind.Data, null));
      if (section.Executable)
        entries.Add(export.Address);
    }

    var image = new BinaryImage(this.Id, isa, mode, ByteOrder.Little, memory.Sections, symbols.ToImmutable(),
      relocations, imports.ToImmutable(), [.. entries.Distinct()]) {
      ObjectType = wide ? "PE32+" : "PE32",
      PreferredImageBase = header.ImageBase,
      EntryPointRva = entryRva,
      Exports = exports
    };
    return BinaryResult<BinaryImage>.Success(image, warnings.ToImmutable());
  }

  private static byte[] NativeHeader(ReadOnlySpan<byte> file, int optional, int optionalSize, int directoryOffset,
      uint directories, int sectionCount) {
    // PEReader reads exactly sixteen directory entries before the sections. Give it a header view
    // with that layout while preserving the original section offsets for every data read.
    const int DirectorySize = 8;
    const int StandardDirectories = 16;
    var standardSize = directoryOffset + StandardDirectories * DirectorySize;
    var used = directoryOffset + (int)Math.Min(directories, StandardDirectories) * DirectorySize;
    var sections = file.Slice(optional + optionalSize, sectionCount * PeBytes.SectionHeaderSize);
    const int DosHeaderSize = 64;
    const int PeSignatureSize = 4;
    var signatureSize = PeSignatureSize + PeBytes.CoffHeaderSize;
    var normalizedOptional = DosHeaderSize + signatureSize;
    var header = new byte[normalizedOptional + standardSize + sections.Length];
    file[..DosHeaderSize].CopyTo(header);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x3c), DosHeaderSize);
    file.Slice(optional - signatureSize, signatureSize + used).CopyTo(header.AsSpan(DosHeaderSize));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(normalizedOptional - 4), (ushort)standardSize);
    sections.CopyTo(header.AsSpan(normalizedOptional + standardSize));
    return header;
  }

  private static int CoffOffset(ReadOnlySpan<byte> file) {
    if (file.Length < 64)
      return -1;
    var offset = PeBytes.U32(file, 0x3c);
    if (offset < 64 || !PeBytes.Fits(file.Length, offset, 4) || !file[(int)offset..].StartsWith("PE\0\0"u8))
      return -1;
    return (int)offset + 4;
  }

  private static bool IsBigObject(ReadOnlySpan<byte> bytes)
    => bytes.Length >= 56 && PeBytes.U32(bytes) == 0xffff0000 && new Guid(bytes.Slice(12, 16)) == _bigObjectClass;

  private static BinaryResult<BinaryImage> Incomplete(string fileName, string detail)
    => BinaryResult<BinaryImage>.Failure(Diagnostic.Create(PeDiagnostics.Incomplete, null, fileName, detail));

  private static BinaryResult<BinaryImage> Unsupported(string field, string value)
    => BinaryResult<BinaryImage>.Failure(Diagnostic.Create(PeDiagnostics.Unsupported, null, field, value));

  private static BinaryResult<BinaryImage> Corrupt(string detail)
    => BinaryResult<BinaryImage>.Failure(Diagnostic.Create(PeDiagnostics.Corrupt, null, detail));

}
