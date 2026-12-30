using System;
using System.Buffers.Binary;
using System.Text;

namespace Polypiler.Core.BinaryFormats.Pe;

/// <summary>Integer and string fields from the PE/COFF file and its bounded tables.</summary>
internal static class PeBytes {

  internal const int CoffHeaderSize = 20;
  internal const int SectionHeaderSize = 40;
  internal const int SymbolSize = 18;

  internal static ushort U16(ReadOnlySpan<byte> bytes, int offset = 0)
    => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);

  internal static uint U32(ReadOnlySpan<byte> bytes, int offset = 0)
    => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

  internal static ulong U64(ReadOnlySpan<byte> bytes, int offset = 0)
    => BinaryPrimitives.ReadUInt64LittleEndian(bytes[offset..]);

  internal static bool Fits(int length, ulong offset, ulong size)
    => offset <= (ulong)length && size <= (ulong)length - offset;

  internal static ReadOnlyMemory<byte> Slice(ReadOnlyMemory<byte> file, ulong offset, ulong size, string table) {
    if (!Fits(file.Length, offset, size))
      throw new PeCorruption($"{table} has offset {offset} and size {size} outside file size {file.Length}");
    return file.Slice((int)offset, (int)size);
  }

  internal static uint Offset(uint start, ulong advance, string table) {
    if (advance > uint.MaxValue - start)
      throw new PeCorruption($"{table} overflows its RVA");
    return start + (uint)advance;
  }

  internal static string FixedString(ReadOnlySpan<byte> bytes) {
    var end = bytes.IndexOf((byte)0);
    return Encoding.ASCII.GetString(end < 0 ? bytes : bytes[..end]);
  }

  internal static string String(ReadOnlySpan<byte> bytes, string table) {
    var end = bytes.IndexOf((byte)0);
    if (end < 0)
      throw new PeCorruption($"{table} does not terminate within its table or section");
    return Encoding.ASCII.GetString(bytes[..end]);
  }

}
