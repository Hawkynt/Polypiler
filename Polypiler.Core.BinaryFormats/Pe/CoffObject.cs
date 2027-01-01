using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.PortableExecutable;
using Polypiler.Core.MachineSemantics;

namespace Polypiler.Core.BinaryFormats.Pe;

internal static class CoffObject {

  private const int RelocationSize = 10;
  private const uint OverflowRelocations = 0x01000000;

  internal static bool CanRead(ReadOnlySpan<byte> file) {
    if (file.Length < PeBytes.CoffHeaderSize || PeBytes.U16(file) is not (0x14c or 0x8664))
      return false;
    var sections = PeBytes.U16(file, 2);
    var tableEnd = PeBytes.CoffHeaderSize + sections * PeBytes.SectionHeaderSize;
    if (sections == 0 || PeBytes.U16(file, 16) != 0 || tableEnd > file.Length)
      return false;
    var pointer = PeBytes.U32(file, 8);
    var count = PeBytes.U32(file, 12);
    return pointer == 0 ? count == 0 : pointer >= tableEnd && PeBytes.Fits(file.Length, pointer, count * (ulong)PeBytes.SymbolSize + 4);
  }

  internal static BinaryResult<BinaryImage> Read(ReadOnlyMemory<byte> file, PEHeaders headers, string isa, string mode, string codecId) {
    var sectionTableEnd = PeBytes.CoffHeaderSize + headers.SectionHeaders.Length * PeBytes.SectionHeaderSize;
    var symbolsAt = (uint)headers.CoffHeader.PointerToSymbolTable;
    var symbolCount = (uint)headers.CoffHeader.NumberOfSymbols;
    var (records, strings) = Tables(file, symbolsAt, symbolCount, sectionTableEnd);

    var sections = ImmutableArray.CreateBuilder<ImageSection>(headers.SectionHeaders.Length);
    foreach (var header in headers.SectionHeaders) {
      var name = SectionName(header.Name, strings.Span);
      sections.Add(PeImageMemory.CreateSection(file, header, name, 0, (uint)header.VirtualSize, false));
    }

    var indexed = new ImageSymbol?[(int)symbolCount];
    var symbols = ImmutableArray.CreateBuilder<ImageSymbol>();
    ReadSymbols(records.Span, strings.Span, sections, indexed, symbols);
    var relocations = ImmutableArray.CreateBuilder<ImageRelocation>();
    var warnings = ImmutableArray.CreateBuilder<Diagnostic>();
    for (var index = 0; index < sections.Count; ++index)
      ReadRelocations(file, headers.SectionHeaders[index], sections[index], indexed, isa == "x64", relocations, warnings);
    var image = new BinaryImage(codecId, isa, mode, ByteOrder.Little, sections.MoveToImmutable(),
      symbols.ToImmutable(), relocations.ToImmutable(), [], []) {
      ObjectType = "COFF",
      PreferredImageBase = 0
    };
    return BinaryResult<BinaryImage>.Success(image, warnings.ToImmutable());
  }

  private static (ReadOnlyMemory<byte> Symbols, ReadOnlyMemory<byte> Strings) Tables(ReadOnlyMemory<byte> file,
      uint offset, uint count, int sectionTableEnd) {
    if (offset == 0 && count == 0)
      return (ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty);
    if (offset < sectionTableEnd)
      throw new PeCorruption("COFF symbol table overlaps the headers");
    var size = count * (ulong)PeBytes.SymbolSize;
    var symbols = PeBytes.Slice(file, offset, size, "COFF symbol table");
    var stringOffset = offset + size;
    var lengthField = PeBytes.Slice(file, stringOffset, 4, "COFF string table size");
    var length = PeBytes.U32(lengthField.Span);
    if (length < 4)
      throw new PeCorruption("COFF string table is shorter than its length field");
    return (symbols, PeBytes.Slice(file, stringOffset, length, "COFF string table"));
  }

  private static string SectionName(string name, ReadOnlySpan<byte> strings) {
    if (!name.StartsWith('/'))
      return name;
    if (!uint.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
      throw new PeCorruption("invalid COFF long section-name offset");
    return LongName(strings, index);
  }

  private static string LongName(ReadOnlySpan<byte> strings, uint index) {
    if (index < 4 || index >= (uint)strings.Length)
      throw new PeCorruption("COFF string offset is outside its table");
    return PeBytes.String(strings[(int)index..], "COFF string");
  }

  private static void ReadSymbols(ReadOnlySpan<byte> records, ReadOnlySpan<byte> strings,
      ImmutableArray<ImageSection>.Builder sections, ImageSymbol?[] indexed, ImmutableArray<ImageSymbol>.Builder symbols) {
    for (var index = 0; index < indexed.Length;) {
      var record = records[(index * PeBytes.SymbolSize)..];
      var name = PeBytes.U32(record) == 0
        ? LongName(strings, PeBytes.U32(record, 4))
        : PeBytes.FixedString(record[..8]);
      var value = PeBytes.U32(record, 8);
      var sectionNumber = (short)PeBytes.U16(record, 12);
      if (sectionNumber < -2 || sectionNumber > sections.Count)
        throw new PeCorruption($"COFF symbol '{name}' has an invalid section number");

      var type = PeBytes.U16(record, 14);
      var storageClass = record[16];
      var auxCount = record[17];
      if (auxCount > indexed.Length - index - 1)
        throw new PeCorruption($"COFF symbol '{name}' has truncated auxiliary records");

      var section = sectionNumber > 0 ? sections[sectionNumber - 1] : null;
      var kind = (type & 0x30, storageClass, section) switch {
        (0x20, _, _) => SymbolKind.Function,
        (_, 6, _) => SymbolKind.Label,
        (_, 2 or 3, { Executable: false }) => SymbolKind.Data,
        _ => SymbolKind.Unknown
      };
      var size = kind == SymbolKind.Function && storageClass == 2 && sectionNumber > 0 && auxCount > 0
        ? PeBytes.U32(record, PeBytes.SymbolSize + 4)
        : 0;
      var symbol = new ImageSymbol(name, value, size, kind, null) {
        Section = section?.Name,
        CoffRecord = new(index, sectionNumber, type, storageClass, auxCount)
      };
      symbols.Add(symbol);
      indexed[index] = symbol;
      index += 1 + auxCount;
    }
  }

  private static void ReadRelocations(ReadOnlyMemory<byte> file, SectionHeader header, ImageSection section, ImageSymbol?[] symbols,
      bool wide, ImmutableArray<ImageRelocation>.Builder relocations, ImmutableArray<Diagnostic>.Builder warnings) {
    var count = (uint)header.NumberOfRelocations;
    var start = (uint)header.PointerToRelocations;
    var overflow = ((uint)header.SectionCharacteristics & OverflowRelocations) != 0;
    if (overflow && count != ushort.MaxValue)
      throw new PeCorruption($"COFF relocation count for '{section.Name}' has an invalid overflow marker");
    if (count == 0)
      return;
    if (start == 0)
      throw new PeCorruption($"COFF relocation table for '{section.Name}' has no file offset");
    if (overflow) {
      var sentinel = PeBytes.Slice(file, start, RelocationSize, "COFF relocation overflow record").Span;
      count = PeBytes.U32(sentinel);
      if (count <= ushort.MaxValue || PeBytes.U32(sentinel, 4) != 0 || PeBytes.U16(sentinel, 8) != 0)
        throw new PeCorruption($"COFF relocation table for '{section.Name}' has an invalid overflow record");
    }
    var records = PeBytes.Slice(file, start, count * (ulong)RelocationSize, $"COFF relocation table for '{section.Name}'").Span;
    for (var offset = overflow ? RelocationSize : 0; offset < records.Length; offset += RelocationSize) {
      var record = records[offset..];
      var address = PeBytes.U32(record);
      var symbolIndex = PeBytes.U32(record, 4);
      var rawType = PeBytes.U16(record, 8);
      var (kind, width) = (wide, rawType) switch {
        (false, 6) => (RelocationKind.Absolute, 4),
        (false, 20) or (true, 4) => (RelocationKind.PcRelative, 4),
        (true, 1) => (RelocationKind.Absolute, 8),
        (true, 3) => (RelocationKind.ImageRelative, 4),
        _ => (RelocationKind.Unsupported, 1)
      };
      if (symbolIndex >= (uint)symbols.Length || symbols[(int)symbolIndex] is not { } symbol)
        throw new PeCorruption($"COFF relocation in '{section.Name}' refers to a missing or auxiliary symbol");
      if ((ulong)address + (uint)width > section.Size)
        throw new PeCorruption($"COFF relocation target is outside '{section.Name}'");

      if (width > 1 && !section.Bytes.IsEmpty && !PeBytes.Fits(section.Bytes.Length, address, (uint)width))
        throw new PeCorruption($"COFF relocation addend is outside file-backed data for '{section.Name}'");
      var addend = (width, section.Bytes.IsEmpty) switch {
        (4, false) => (int)PeBytes.U32(section.Bytes.Span, (int)address),
        (8, false) => (long)PeBytes.U64(section.Bytes.Span, (int)address),
        _ => 0L
      };
      if (kind == RelocationKind.PcRelative)
        addend -= width;
      if (kind == RelocationKind.Unsupported)
        warnings.Add(Diagnostic.Create(PeDiagnostics.UnsupportedRelocation, null, rawType, $"{section.Name}+0x{address:X}"));
      relocations.Add(new(address, kind, symbol.Name, addend, rawType) {
        TargetSection = section.Name,
        CoffSymbolIndex = symbolIndex
      });
    }
  }

}
