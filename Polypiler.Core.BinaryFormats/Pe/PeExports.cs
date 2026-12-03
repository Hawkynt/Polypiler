using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.PortableExecutable;

namespace Polypiler.Core.BinaryFormats.Pe;

internal static class PeExports {

  internal static ImmutableArray<ImageExport> Read(PeImageMemory memory, DirectoryEntry entry, ImmutableArray<ImageImport>.Builder imports) {
    var directory = memory.Directory(entry, "export directory").Span;
    if (directory.IsEmpty)
      return [];
    if (directory.Length < 40)
      throw new PeCorruption("export directory header is truncated");

    var ordinalBase = PeBytes.U32(directory, 16);
    var count = PeBytes.U32(directory, 20);
    var nameCount = PeBytes.U32(directory, 24);
    var addressRva = PeBytes.U32(directory, 28);
    var addressTable = memory.Range(addressRva, count * 4UL, "export address table").Span;
    var nameTable = memory.Range(PeBytes.U32(directory, 32), nameCount * 4UL, "export name table").Span;
    var ordinalTable = memory.Range(PeBytes.U32(directory, 36), nameCount * 2UL, "export ordinal table").Span;
    var names = new Dictionary<uint, List<string>>();
    for (var index = 0; index < (int)nameCount; ++index) {
      var ordinal = (uint)PeBytes.U16(ordinalTable, index * 2);
      if (ordinal >= count || PeBytes.U32(addressTable, (int)ordinal * 4) == 0)
        throw new PeCorruption("export name points to a missing export address");
      var name = PeBytes.String(memory.Tail(PeBytes.U32(nameTable, index * 4), "export name").Span, "export name");
      if (!names.TryGetValue(ordinal, out var aliases))
        names.Add(ordinal, aliases = []);
      aliases.Add(name);
    }

    var result = ImmutableArray.CreateBuilder<ImageExport>();
    var directoryRva = (uint)entry.RelativeVirtualAddress;
    for (var index = 0; index < (int)count; ++index) {
      var rva = PeBytes.U32(addressTable, index * 4);
      if (rva == 0)
        continue;
      var ordinal = PeBytes.Offset(ordinalBase, (uint)index, "export ordinal");
      var isForwarder = rva >= directoryRva && rva - directoryRva < (uint)directory.Length;
      var forwarder = isForwarder ? PeBytes.String(directory[(int)(rva - directoryRva)..], "export forwarder") : null;
      var address = forwarder is null ? memory.ExportAddress(rva) : memory.Address(rva);
      if (forwarder is not null)
        imports.Add(ForwardedImport(memory.Address(PeBytes.Offset(addressRva, (uint)index * 4, "export address table")), forwarder));
      if (names.TryGetValue((uint)index, out var aliases)) {
        foreach (var name in aliases)
          result.Add(new(name, ordinal, rva, address, forwarder));
      } else
        result.Add(new(null, ordinal, rva, address, forwarder));
    }
    return result.ToImmutable();
  }

  private static ImageImport ForwardedImport(ulong slot, string forwarder) {
    var separator = forwarder.LastIndexOf('.');
    if (separator <= 0 || separator == forwarder.Length - 1)
      throw new PeCorruption("export forwarder does not name a library and symbol");
    var library = forwarder[..separator];
    var symbol = forwarder[(separator + 1)..];
    if (symbol[0] != '#')
      return new(slot, symbol, library, null) { IsForwardedExport = true };
    if (!ushort.TryParse(symbol.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal))
      throw new PeCorruption("export forwarder has an invalid ordinal");
    return new(slot, string.Empty, library, ordinal) { IsForwardedExport = true };
  }

}
