using System;
using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Polypiler.Core.BinaryFormats.Dos;

/// <summary>
/// Reads a DOS MZ executable without modifying its bytes: validates the 28-byte fixed header,
/// declared page extent, relocation table bounds and relocation target words, and preserves the
/// header, load module and trailing overlay slices.
/// </summary>
public static class MzReader {

  /// <summary>The length of the documented fixed DOS MZ header in bytes.</summary>
  public const int FixedHeaderSize = 28;

  /// <summary>The size of one DOS MZ page in bytes.</summary>
  public const int PageSize = 512;

  /// <summary>The size of one DOS paragraph in bytes.</summary>
  public const int ParagraphSize = 16;

  /// <summary>The size of one DOS relocation entry in bytes (offset word followed by segment word).</summary>
  public const int RelocationEntrySize = 4;

  /// <summary>The standard little-endian <c>MZ</c> signature word (<c>4D 5A</c>).</summary>
  public const ushort MzSignature = 0x5A4D;

  /// <summary>The legacy little-endian <c>ZM</c> signature word (<c>5A 4D</c>).</summary>
  public const ushort ZmSignature = 0x4D5A;

  /// <summary>Reads a DOS MZ executable from raw file bytes.</summary>
  /// <param name="file">The file bytes.</param>
  /// <param name="fileName">The file name used in diagnostics.</param>
  /// <returns>The parsed executable (with <c>PLY3645</c> when trailing overlay bytes are present), or diagnostics.</returns>
  public static BinaryResult<MzExecutable> Read(ReadOnlyMemory<byte> file, string fileName) {
    ArgumentNullException.ThrowIfNull(fileName);
    var span = file.Span;
    if (span.Length < FixedHeaderSize)
      return InvalidHeader($"file is {span.Length} byte(s); at least {FixedHeaderSize} bytes are required");

    var signature = U16(span, 0x00);
    if (signature is not (MzSignature or ZmSignature))
      return InvalidHeader($"unsupported signature 0x{signature:X4}; expected MZ or ZM");

    var format = BinaryCodecRegistry.KnownFormat(span);
    if (format != "MZ")
      return BinaryResult<MzExecutable>.Failure(Diagnostic.Create(MzDiagnostics.ExtendedFormat, null, fileName, format!));

    var header = new MzHeader(
      signature,
      U16(span, 0x02),
      U16(span, 0x04),
      U16(span, 0x06),
      U16(span, 0x08),
      U16(span, 0x0A),
      U16(span, 0x0C),
      U16(span, 0x0E),
      U16(span, 0x10),
      U16(span, 0x12),
      U16(span, 0x14),
      U16(span, 0x16),
      U16(span, 0x18),
      U16(span, 0x1A));

    if (header.Pages == 0)
      return InvalidHeader("page count must be at least 1");
    if (header.LastPageBytes >= PageSize)
      return InvalidHeader($"last-page byte count {header.LastPageBytes} must be in 0..511");

    var declaredSize = header.LastPageBytes == 0
      ? header.Pages * PageSize
      : (header.Pages - 1) * PageSize + header.LastPageBytes;
    if (declaredSize > span.Length)
      return InvalidHeader($"declared size {declaredSize} exceeds file length {span.Length}");

    var headerSize = header.HeaderParagraphs * ParagraphSize;
    if (headerSize < FixedHeaderSize)
      return InvalidHeader($"header size {headerSize} is smaller than the {FixedHeaderSize}-byte fixed header");
    if (headerSize > declaredSize)
      return InvalidHeader($"header size {headerSize} exceeds declared size {declaredSize}");
    if (headerSize == declaredSize)
      return InvalidHeader("declared load module is empty");

    var bodyLength = declaredSize - headerSize;
    var relocations = ImmutableArray.CreateBuilder<MzRelocation>(header.RelocationCount);
    if (header.RelocationCount > 0) {
      if (header.RelocationTableOffset < FixedHeaderSize)
        return InvalidHeader($"relocation table offset 0x{header.RelocationTableOffset:X4} overlaps the fixed header");
      var tableEnd = header.RelocationTableOffset + header.RelocationCount * RelocationEntrySize;
      if (tableEnd > headerSize)
        return InvalidHeader($"relocation table end {tableEnd} exceeds header size {headerSize}");

      for (var index = 0; index < header.RelocationCount; ++index) {
        var entry = header.RelocationTableOffset + index * RelocationEntrySize;
        var offset = U16(span, entry);
        var segment = U16(span, entry + 2);
        var target = (segment << 4) + offset;
        if (target + sizeof(ushort) > bodyLength)
          return BinaryResult<MzExecutable>.Failure(Diagnostic.Create(MzDiagnostics.InvalidRelocation, null, index, segment, offset));
        relocations.Add(new(segment, offset));
      }
    }

    var executable = new MzExecutable(
      header,
      relocations.MoveToImmutable(),
      file[..headerSize],
      file.Slice(headerSize, bodyLength),
      file[declaredSize..]);

    if (executable.Overlay.IsEmpty)
      return BinaryResult<MzExecutable>.Success(executable);
    return BinaryResult<MzExecutable>.Success(executable, [Diagnostic.Create(MzDiagnostics.OverlayPresent, null, executable.Overlay.Length)]);
  }

  private static ushort U16(ReadOnlySpan<byte> span, int offset)
    => BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(offset, sizeof(ushort)));

  private static BinaryResult<MzExecutable> InvalidHeader(string reason)
    => BinaryResult<MzExecutable>.Failure(Diagnostic.Create(MzDiagnostics.InvalidHeader, null, reason));

}
