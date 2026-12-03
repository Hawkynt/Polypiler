using System.Collections.Immutable;
using System.Reflection.PortableExecutable;

namespace Polypiler.Core.BinaryFormats.Pe;

internal static class PeBaseRelocations {

  internal static ImmutableArray<ImageRelocation> Read(PeImageMemory memory, DirectoryEntry entry,
      ImmutableArray<Diagnostic>.Builder warnings) {
    var data = memory.Directory(entry, "base relocation directory").Span;
    var result = ImmutableArray.CreateBuilder<ImageRelocation>();
    while (!data.IsEmpty) {
      if (data.Length < 8)
        throw new PeCorruption("base relocation block header is truncated");
      var page = PeBytes.U32(data);
      var size = PeBytes.U32(data, 4);
      if (size < 8 || size > data.Length || (size & 1) != 0)
        throw new PeCorruption("base relocation block size is invalid");

      for (var offset = 8; offset < (int)size; offset += 2) {
        var encoded = PeBytes.U16(data, offset);
        var rawType = encoded >> 12;
        var rva = PeBytes.Offset(page, (uint)(encoded & 0xfff), "base relocation");
        var address = memory.Address(rva);
        var kind = rawType switch {
          0 => RelocationKind.Padding,
          3 or 10 => RelocationKind.BaseRelative,
          _ => RelocationKind.Unsupported
        };
        var width = rawType switch { 0 => 0, 3 => 4, 4 => 2, 10 => 8, _ => 1 };
        if (width > 0)
          memory.FindSection(address, (uint)width, "base relocation target");

        short addend = 0;
        if (rawType == 4) {
          offset += 2;
          if (offset >= (int)size)
            throw new PeCorruption("HIGHADJ base relocation is missing its following addend");
          addend = (short)PeBytes.U16(data, offset);
        }
        if (kind == RelocationKind.Unsupported)
          warnings.Add(Diagnostic.Create(PeDiagnostics.UnsupportedRelocation, null, rawType, $"0x{address:X}"));
        result.Add(new(address, kind, null, addend, rawType));
      }
      data = data[(int)size..];
    }
    return result.ToImmutable();
  }

}
