using System;
using System.Collections.Generic;

namespace Polypiler.Core.IR.Strings;

/// <summary>The encoding of a string of the IR (<c>string&lt;enc&gt;</c>, #379): what its code units are and which sequences of them are well formed.</summary>
public enum TextEncoding {

  /// <summary>Code units of 8 bits, each a scalar below U+0080; a unit of 0x80 or more is malformed.</summary>
  Ascii,

  /// <summary>Code units of 8 bits, each the scalar of its value (ISO/IEC 8859-1); every sequence is well formed.</summary>
  Latin1,

  /// <summary>UTF-8 (The Unicode Standard, ch. 3, D92): code units of 8 bits, one to four per scalar.</summary>
  Utf8,

  /// <summary>UTF-16 in little-endian order (D91): code units of 16 bits, one or a surrogate pair per scalar.</summary>
  Utf16Le

}

/// <summary>What an index or a length of a string counts.</summary>
public enum IndexUnit {

  /// <summary>Code units of the string's encoding: bytes of UTF-8, 16-bit units of UTF-16.</summary>
  CodeUnit,

  /// <summary>Unicode scalar values; in a string that is not well formed, each maximal subpart of an ill-formed sequence counts as one, as U+FFFD.</summary>
  Scalar

}

/// <summary>What <c>StrSlice</c> does when a cut in code units falls inside a scalar.</summary>
public enum SliceBoundary {

  /// <summary>The slice traps with <see cref="IrTrap.InvalidCast"/>, as Rust's slicing of a <c>str</c> panics.</summary>
  Trap,

  /// <summary>The slice is taken anyway; its result is a string of the <c>[unvalidated]</c> type.</summary>
  Allow

}

/// <summary>What <c>StrFromUnits</c> does with an ill-formed sequence of code units.</summary>
public enum UnitsPolicy {

  /// <summary>It traps with <see cref="IrTrap.InvalidCast"/>, as Rust's <c>String::from_utf8</c> fails.</summary>
  Validate,

  /// <summary>Each maximal subpart becomes U+FFFD, as Rust's <c>String::from_utf8_lossy</c> and Python's <c>errors="replace"</c> do; only for the Unicode encodings.</summary>
  Lossy,

  /// <summary>The units are taken as they are into a string of the <c>[unvalidated]</c> type, as a C# string holds a lone surrogate.</summary>
  Unvalidated

}

/// <summary>The names and the code units of the encodings.</summary>
public static class TextEncodings {

  private static readonly Dictionary<string, TextEncoding> _byName = new(StringComparer.Ordinal) {
    ["ascii"] = TextEncoding.Ascii, ["latin1"] = TextEncoding.Latin1, ["utf8"] = TextEncoding.Utf8, ["utf16le"] = TextEncoding.Utf16Le
  };

  /// <summary>Every encoding.</summary>
  public static IReadOnlyList<TextEncoding> All { get; } = Enum.GetValues<TextEncoding>();

  /// <summary>The name of an encoding as the IR spells it: <c>ascii</c>, <c>latin1</c>, <c>utf8</c>, <c>utf16le</c>.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <returns>The name.</returns>
  public static string Name(TextEncoding encoding) => encoding switch {
    TextEncoding.Ascii => "ascii",
    TextEncoding.Latin1 => "latin1",
    TextEncoding.Utf8 => "utf8",
    _ => "utf16le"
  };

  /// <summary>The encoding a name spells, or <see langword="null"/> for a name that is none.</summary>
  /// <param name="name">The name, exactly as <see cref="Name"/> writes it.</param>
  /// <returns>The encoding, or <see langword="null"/>.</returns>
  public static TextEncoding? Parse(string? name) => name is not null && _byName.TryGetValue(name, out var encoding) ? encoding : null;

  /// <summary>The type of a code unit: <c>u16</c> of UTF-16, <c>u8</c> of every other encoding.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <returns>The type.</returns>
  public static IrType CodeUnit(TextEncoding encoding) => encoding == TextEncoding.Utf16Le ? IrType.U16 : IrType.U8;

  /// <summary>Whether a string of the encoding can hold U+FFFD, the replacement of <see cref="UnitsPolicy.Lossy"/>.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <returns><see langword="true"/> for UTF-8 and UTF-16.</returns>
  public static bool IsUnicode(TextEncoding encoding) => encoding is TextEncoding.Utf8 or TextEncoding.Utf16Le;

}
