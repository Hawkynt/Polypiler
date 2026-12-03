using System;
using System.Collections.Immutable;
using System.Reflection.PortableExecutable;

namespace Polypiler.Core.BinaryFormats.Pe;

internal static class PeImports {

  internal static ImmutableArray<ImageImport> Read(PeImageMemory memory, DirectoryEntry entry, bool wide) {
    const int DescriptorSize = 20;
    var descriptors = memory.Directory(entry, "import directory").Span;
    if (descriptors.IsEmpty)
      return [];

    var result = ImmutableArray.CreateBuilder<ImageImport>();
    while (descriptors.Length >= DescriptorSize) {
      var descriptor = descriptors[..DescriptorSize];
      if (descriptor.IndexOfAnyExcept((byte)0) < 0)
        return result.ToImmutable();

      var lookupRva = PeBytes.U32(descriptor);
      var nameRva = PeBytes.U32(descriptor, 12);
      var addressRva = PeBytes.U32(descriptor, 16);
      if (nameRva == 0 || addressRva == 0)
        throw new PeCorruption("import descriptor has no library name or address table");
      var library = PeBytes.String(memory.Tail(nameRva, "import library name").Span, "import library name");
      ReadTable(memory, lookupRva == 0 ? addressRva : lookupRva, addressRva, library, wide, result);
      descriptors = descriptors[DescriptorSize..];
    }
    throw new PeCorruption("import directory has no terminal descriptor");
  }

  private static void ReadTable(PeImageMemory memory, uint lookupRva, uint addressRva, string library, bool wide,
      ImmutableArray<ImageImport>.Builder result) {
    var width = wide ? 8 : 4;
    var flag = wide ? 1UL << 63 : 1UL << 31;
    var lookup = memory.Tail(lookupRva, "import lookup table").Span;
    var addresses = memory.Tail(addressRva, "import address table");
    var length = Math.Min(lookup.Length, addresses.Length);
    for (var offset = 0; offset <= length - width; offset += width) {
      var value = wide ? PeBytes.U64(lookup, offset) : PeBytes.U32(lookup, offset);
      if (value == 0)
        return;
      var slot = memory.Address(PeBytes.Offset(addressRva, (uint)offset, "import address table"));
      if ((value & flag) != 0) {
        if ((value & ~(flag | ushort.MaxValue)) != 0)
          throw new PeCorruption("import ordinal has nonzero reserved bits");
        result.Add(new(slot, string.Empty, library, (ushort)value));
      } else {
        if (value > int.MaxValue)
          throw new PeCorruption("import name RVA has nonzero reserved bits");
        var name = memory.Tail((uint)value, "import hint/name").Span;
        if (name.Length < 3)
          throw new PeCorruption("import hint/name is truncated");
        result.Add(new(slot, PeBytes.String(name[2..], "import name"), library, null));
      }
    }
    throw new PeCorruption("import lookup or address table has no terminal entry");
  }

}
