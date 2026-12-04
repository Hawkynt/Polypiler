using System;
using System.Collections.Generic;
using System.Text;

namespace Polypiler.Core.IR;

/// <summary>
/// The text of a host file as the IR states it (#1760, ADR 0010 item 4), following Python's
/// <c>open()</c> and <c>io.TextIOWrapper</c>: the five encodings with strict errors and the five newline
/// handlings. The interpreter reads and writes text through it, so every host gives the same text.
/// </summary>
public static class IrFileText {

  private static readonly UTF8Encoding _utf8 = new(false, true);

  private static readonly UnicodeEncoding _utf16 = new(false, false, true);

  private static readonly UnicodeEncoding _utf16BigEndian = new(true, false, true);

  /// <summary>The bytes of text in an encoding, a byte order mark first where one is due at the start of a file.</summary>
  /// <param name="text">The text, its newlines translated already.</param>
  /// <param name="encoding">The encoding.</param>
  /// <param name="atStart">Whether nothing was written to the file yet, so that <c>utf-8-sig</c> and <c>utf-16</c> write their mark.</param>
  /// <returns>The bytes.</returns>
  /// <exception cref="IrIoException">A code point the encoding cannot hold, or a lone surrogate, with the kind <see cref="IrIoErrorKind.InvalidData"/>.</exception>
  public static byte[] Encode(string text, IrTextEncoding encoding, bool atStart) {
    try {
      switch (encoding) {
        case IrTextEncoding.Latin1 or IrTextEncoding.Ascii:
          var limit = encoding == IrTextEncoding.Latin1 ? 0xFF : 0x7F;
          var bytes = new byte[text.Length];
          for (var index = 0; index < text.Length; ++index)
            bytes[index] = text[index] <= limit ? (byte)text[index] : throw Invalid($"'{IrHostFiles.Name(encoding)}' codec can't encode character '\\u{(int)text[index]:x4}' in position {index}");

          return bytes;
        case IrTextEncoding.Utf16:
          return Marked(atStart ? [0xFF, 0xFE] : [], _utf16.GetBytes(text));
        default:
          return Marked(atStart && encoding == IrTextEncoding.Utf8Sig ? [0xEF, 0xBB, 0xBF] : [], _utf8.GetBytes(text));
      }
    } catch (EncoderFallbackException exception) {
      throw Invalid($"'{IrHostFiles.Name(encoding)}' codec can't encode: {exception.Message}");
    }
  }

  /// <summary>The text of the bytes of a file in an encoding; a byte order mark at the start is skipped where the encoding has one.</summary>
  /// <param name="bytes">The bytes, from the start of the file.</param>
  /// <param name="encoding">The encoding.</param>
  /// <returns>The text, its newlines not translated yet.</returns>
  /// <exception cref="IrIoException">Bytes that do not decode, with the kind <see cref="IrIoErrorKind.InvalidData"/>.</exception>
  public static string Decode(byte[] bytes, IrTextEncoding encoding) {
    try {
      switch (encoding) {
        case IrTextEncoding.Latin1 or IrTextEncoding.Ascii:
          var chars = new char[bytes.Length];
          for (var index = 0; index < bytes.Length; ++index)
            chars[index] = encoding == IrTextEncoding.Latin1 || bytes[index] < 0x80 ? (char)bytes[index] : throw Invalid($"'ascii' codec can't decode byte 0x{bytes[index]:x2} in position {index}");

          return new string(chars);
        case IrTextEncoding.Utf16:
          if (bytes.Length % 2 != 0)
            throw Invalid("'utf-16' codec can't decode the last byte: truncated data");

          // A text file of CPython reads UTF-16 by its mark: without one, it refuses the stream.
          var bigEndian = bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF;
          if (bytes.Length > 0 && !bigEndian && !(bytes[0] == 0xFF && bytes[1] == 0xFE))
            throw Invalid("'utf-16' codec can't decode bytes in position 0-1: Stream does not start with BOM");

          return (bigEndian ? _utf16BigEndian : _utf16).GetString(bytes, Math.Min(2, bytes.Length), Math.Max(0, bytes.Length - 2));
        default:
          var skip = encoding == IrTextEncoding.Utf8Sig && bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
          return _utf8.GetString(bytes, skip, bytes.Length - skip);
      }
    } catch (DecoderFallbackException exception) {
      throw Invalid($"'{IrHostFiles.Name(encoding)}' codec can't decode: {exception.Message}");
    }
  }

  /// <summary>Text to be written with its <c>\n</c> translated as a newline handling says.</summary>
  /// <param name="text">The text.</param>
  /// <param name="newline">The newline handling.</param>
  /// <param name="separator">The host's line separator, which <see cref="IrNewline.Universal"/> writes.</param>
  /// <returns>The text to encode.</returns>
  public static string Written(string text, IrNewline newline, string separator) => newline switch {
    IrNewline.Universal => text.Replace("\n", separator),
    IrNewline.Crlf => text.Replace("\n", "\r\n"),
    IrNewline.Cr => text.Replace("\n", "\r"),
    _ => text
  };

  /// <summary>Decoded text as a newline handling reads it: universal newlines turn <c>\r\n</c> and <c>\r</c> into <c>\n</c>, every other handling keeps it.</summary>
  /// <param name="text">The decoded text.</param>
  /// <param name="newline">The newline handling.</param>
  /// <returns>The text read.</returns>
  public static string Read(string text, IrNewline newline) => newline == IrNewline.Universal ? text.Replace("\r\n", "\n").Replace('\r', '\n') : text;

  /// <summary>The end of the line that starts at a position of text read: after its terminator, or the end of the text.</summary>
  /// <param name="text">The text read (<see cref="Read"/>).</param>
  /// <param name="start">Where the line starts.</param>
  /// <param name="newline">The newline handling, which says what ends a line.</param>
  /// <returns>The position after the line.</returns>
  public static int LineEnd(string text, int start, IrNewline newline) {
    for (var index = start; index < text.Length; ++index) {
      var feed = index + 1 < text.Length && text[index + 1] == '\n';
      switch (text[index]) {
        case '\n' when newline is not (IrNewline.Crlf or IrNewline.Cr):
          return index + 1;
        case '\r' when newline is IrNewline.Untranslated or IrNewline.Cr:
          return index + (newline == IrNewline.Untranslated && feed ? 2 : 1);
        case '\r' when newline == IrNewline.Crlf && feed:
          return index + 2;
      }
    }

    return text.Length;
  }

  /// <summary>The end of the line of bytes that starts at a position: after its <c>\n</c>, or the end.</summary>
  /// <param name="bytes">The bytes.</param>
  /// <param name="start">Where the line starts.</param>
  /// <returns>The position after the line.</returns>
  public static int LineEnd(IReadOnlyList<byte> bytes, int start) {
    for (var index = start; index < bytes.Count; ++index)
      if (bytes[index] == (byte)'\n')
        return index + 1;

    return bytes.Count;
  }

  private static byte[] Marked(byte[] mark, byte[] bytes) {
    var marked = new byte[mark.Length + bytes.Length];
    mark.CopyTo(marked, 0);
    bytes.CopyTo(marked, mark.Length);
    return marked;
  }

  private static IrIoException Invalid(string message) => new(IrIoErrorKind.InvalidData, null, message);

}

/// <summary>A host operation that failed (ADR 0010 item 3), as a host reports it to the interpreter, which raises an <see cref="IrExceptionClass.IoError"/> of it.</summary>
/// <param name="kind">What failed.</param>
/// <param name="path">The path it concerns, or <see langword="null"/>.</param>
/// <param name="message">The platform's message.</param>
public sealed class IrIoException(IrIoErrorKind kind, string? path, string message) : Exception(message) {

  /// <summary>What failed.</summary>
  public IrIoErrorKind Kind { get; } = kind;

  /// <summary>The path it concerns, or <see langword="null"/>.</summary>
  public string? Path { get; } = path;

}
