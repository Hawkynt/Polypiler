using System;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection.PortableExecutable;

namespace Polypiler.Core.BinaryFormats.Pe;

internal sealed class PeImageMemory(ulong imageBase, bool thumb, ImmutableArray<ImageSection> sections) {

  internal ImmutableArray<ImageSection> Sections { get; } = sections;

  internal static PeImageMemory Create(ReadOnlyMemory<byte> file, PEHeader header, ImmutableArray<SectionHeader> sections, bool wide, bool thumb) {
    var imageSize = (uint)header.SizeOfImage;
    var maxAddress = wide ? ulong.MaxValue : uint.MaxValue;
    if (imageSize == 0 || header.ImageBase > maxAddress - (imageSize - 1UL))
      throw new PeCorruption("image does not fit the machine's address space");

    var mapped = ImmutableArray.CreateBuilder<ImageSection>(sections.Length);
    foreach (var section in sections) {
      var rva = (uint)section.VirtualAddress;
      var virtualSize = (uint)section.VirtualSize;
      var rawSize = (uint)section.SizeOfRawData;
      if (rva > imageSize || Math.Max(virtualSize, rawSize) > imageSize - rva)
        throw new PeCorruption($"section '{section.Name}' falls outside the image");
      mapped.Add(CreateSection(file, section, section.Name, header.ImageBase + rva, virtualSize, true));
    }

    ulong? last = null;
    foreach (var section in mapped.Where(section => section.Size != 0).OrderBy(section => section.Address)) {
      if (last >= section.Address)
        throw new PeCorruption($"section '{section.Name}' overlaps another section");
      last = section.Address + (section.Size - 1);
    }
    return new(header.ImageBase, thumb, mapped.MoveToImmutable());
  }

  internal static ImageSection CreateSection(ReadOnlyMemory<byte> file, SectionHeader header, string name, ulong address, uint virtualSize, bool allocated) {
    const uint UninitializedData = 0x80;
    const uint Execute = 0x20000000;
    const uint Read = 0x40000000;
    const uint Write = 0x80000000;
    var flags = (uint)header.SectionCharacteristics;
    var rawSize = (uint)header.SizeOfRawData;
    var rawOffset = (uint)header.PointerToRawData;
    ReadOnlyMemory<byte> bytes = default;
    if (rawSize > 0) {
      if (rawOffset != 0)
        bytes = PeBytes.Slice(file, rawOffset, rawSize, $"section '{name}'");
      else if ((flags & UninitializedData) == 0)
        throw new PeCorruption($"section '{name}' has a data size with no file offset");
    }
    return new(name, address, bytes, virtualSize, (flags & Read) != 0, (flags & Write) != 0, (flags & Execute) != 0) {
      Allocated = allocated,
      Characteristics = flags,
      DeclaredRawSize = rawSize
    };
  }

  internal ulong Address(uint rva) {
    if (rva > ulong.MaxValue - imageBase)
      throw new PeCorruption("RVA overflows its preferred address");
    return imageBase + rva;
  }

  internal ulong CodeAddress(uint rva) => this.Address(thumb ? rva & ~1u : rva);

  internal ulong ExportAddress(uint rva) {
    var address = this.Address(rva);
    var codeAddress = this.CodeAddress(rva);
    return this.Sections.Any(section => section.Executable && section.Contains(codeAddress)) ? codeAddress : address;
  }

  internal ImageSection FindSection(ulong address, ulong size, string table) {
    foreach (var section in this.Sections)
      if (section.Contains(address) && size <= section.Size - (address - section.Address))
        return section;
    throw new PeCorruption($"{table} is outside a mapped section");
  }

  internal ReadOnlyMemory<byte> Tail(uint rva, string table) {
    var address = this.Address(rva);
    var section = this.FindSection(address, 1, table);
    var offset = address - section.Address;
    if (offset >= (ulong)section.Bytes.Length)
      throw new PeCorruption($"{table} is outside file-backed section data");
    return section.Bytes[(int)offset..];
  }

  internal ReadOnlyMemory<byte> Range(uint rva, ulong size, string table) {
    if (size == 0)
      return ReadOnlyMemory<byte>.Empty;
    return PeBytes.Slice(this.Tail(rva, table), 0, size, table);
  }

  internal ReadOnlyMemory<byte> Directory(DirectoryEntry entry, string table) {
    if (entry.RelativeVirtualAddress == 0 && entry.Size == 0)
      return ReadOnlyMemory<byte>.Empty;
    if (entry.RelativeVirtualAddress == 0 || entry.Size == 0)
      throw new PeCorruption($"{table} has an incomplete directory entry");
    return this.Range((uint)entry.RelativeVirtualAddress, (uint)entry.Size, table);
  }

}
