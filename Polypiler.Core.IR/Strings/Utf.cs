using System;
using System.Collections.Generic;

namespace Polypiler.Core.IR.Strings;

/// <summary>One scalar of a string, or one maximal subpart of an ill-formed sequence in it.</summary>
/// <param name="Start">The index of its first code unit.</param>
/// <param name="Length">Its code units.</param>
/// <param name="Scalar">The scalar it encodes, or U+FFFD for an ill-formed subpart.</param>
/// <param name="WellFormed">Whether it encodes a scalar.</param>
public readonly record struct TextSegment(int Start, int Length, int Scalar, bool WellFormed);

/// <summary>
/// Decoding, encoding and validation of the code units of each <see cref="TextEncoding"/>, written from
/// The Unicode Standard 16.0, ch. 3: the well-formed UTF-8 byte sequences of Table 3-7 (D92), the
/// surrogate pairs of UTF-16 (D91), and the substitution of U+FFFD for each <i>maximal subpart</i> of
/// an ill-formed sequence (D93b, "U+FFFD Substitution of Maximal Subparts"), which is what Rust's
/// <c>String::from_utf8_lossy</c> and Python's <c>errors="replace"</c> do.
/// </summary>
public static class Utf {

  /// <summary>The replacement character.</summary>
  public const int Replacement = 0xFFFD;

  /// <summary>The greatest scalar value.</summary>
  public const int MaxScalar = 0x10FFFF;

  /// <summary>Whether a number is a Unicode scalar value: 0 to U+10FFFF without the surrogates U+D800 to U+DFFF.</summary>
  /// <param name="value">The number.</param>
  /// <returns><see langword="true"/> for a scalar value.</returns>
  public static bool IsScalar(long value) => value is >= 0 and <= MaxScalar and not (>= 0xD800 and <= 0xDFFF);

  /// <summary>The scalar or ill-formed subpart that starts at an index.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <param name="units">The code units.</param>
  /// <param name="index">An index below the count of units.</param>
  /// <returns>The segment.</returns>
  public static TextSegment Next(TextEncoding encoding, IReadOnlyList<ushort> units, int index) {
    var first = units[index];
    return encoding switch {
      TextEncoding.Latin1 => new(index, 1, first, true),
      TextEncoding.Ascii => first < 0x80 ? new(index, 1, first, true) : Malformed(index, 1),
      TextEncoding.Utf8 => NextUtf8(units, index),
      _ => NextUtf16(units, index)
    };
  }

  private static TextSegment Malformed(int index, int length) => new(index, length, Replacement, false);

  /// <summary>
  /// A UTF-8 sequence after Table 3-7: the lead byte fixes the count of trail bytes and the range of
  /// the first of them (which excludes overlong forms, surrogates and values above U+10FFFF); every
  /// later trail byte is 80..BF. A lead byte that starts no sequence is a subpart of one byte; a
  /// sequence cut short is a subpart of the bytes it got right.
  /// </summary>
  private static TextSegment NextUtf8(IReadOnlyList<ushort> units, int index) {
    var lead = units[index];
    if (lead < 0x80)
      return new(index, 1, lead, true);

    var (trail, low, high, value) = lead switch {
      >= 0xC2 and <= 0xDF => (1, 0x80, 0xBF, lead & 0x1F),
      0xE0 => (2, 0xA0, 0xBF, lead & 0x0F),
      >= 0xE1 and <= 0xEC or 0xEE or 0xEF => (2, 0x80, 0xBF, lead & 0x0F),
      0xED => (2, 0x80, 0x9F, lead & 0x0F),
      0xF0 => (3, 0x90, 0xBF, lead & 0x07),
      >= 0xF1 and <= 0xF3 => (3, 0x80, 0xBF, lead & 0x07),
      0xF4 => (3, 0x80, 0x8F, lead & 0x07),
      _ => (0, 0, 0, 0)
    };
    if (trail == 0)
      return Malformed(index, 1);

    for (var count = 1; count <= trail; ++count) {
      var at = index + count;
      if (at >= units.Count || units[at] < low || units[at] > high)
        return Malformed(index, count);

      value = (value << 6) | (units[at] & 0x3F);
      (low, high) = (0x80, 0xBF);
    }

    return new(index, trail + 1, value, true);
  }

  /// <summary>A UTF-16 code unit, or a high surrogate followed by a low one; any other surrogate is a subpart of one unit.</summary>
  private static TextSegment NextUtf16(IReadOnlyList<ushort> units, int index) {
    var first = units[index];
    if (first is < 0xD800 or > 0xDFFF)
      return new(index, 1, first, true);

    if (first <= 0xDBFF && index + 1 < units.Count && units[index + 1] is >= 0xDC00 and <= 0xDFFF)
      return new(index, 2, 0x10000 + ((first - 0xD800) << 10) + (units[index + 1] - 0xDC00), true);

    return Malformed(index, 1);
  }

  /// <summary>Every scalar and ill-formed subpart of a string, in order.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <param name="units">The code units.</param>
  /// <returns>The segments, which cover every unit once.</returns>
  public static IReadOnlyList<TextSegment> Segments(TextEncoding encoding, IReadOnlyList<ushort> units) {
    var segments = new List<TextSegment>();
    for (var index = 0; index < units.Count; index += segments[^1].Length)
      segments.Add(Next(encoding, units, index));

    return segments;
  }

  /// <summary>The index of the first unit of the first ill-formed subpart, or -1 when the units are well formed.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <param name="units">The code units.</param>
  /// <returns>The index, or -1.</returns>
  public static int FirstMalformed(TextEncoding encoding, IReadOnlyList<ushort> units) {
    for (var index = 0; index < units.Count;) {
      var segment = Next(encoding, units, index);
      if (!segment.WellFormed)
        return index;

      index += segment.Length;
    }

    return -1;
  }

  /// <summary>Whether the units are a well-formed string of the encoding.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <param name="units">The code units.</param>
  /// <returns><see langword="true"/> when no subpart is ill formed.</returns>
  public static bool IsWellFormed(TextEncoding encoding, IReadOnlyList<ushort> units) => FirstMalformed(encoding, units) < 0;

  /// <summary>The units with each maximal subpart of an ill-formed sequence replaced by U+FFFD in the encoding.</summary>
  /// <param name="encoding">A Unicode encoding (<see cref="TextEncodings.IsUnicode"/>).</param>
  /// <param name="units">The code units.</param>
  /// <returns>A well-formed sequence of code units.</returns>
  public static ushort[] Lossy(TextEncoding encoding, IReadOnlyList<ushort> units) {
    var result = new List<ushort>(units.Count);
    foreach (var segment in Segments(encoding, units))
      if (segment.WellFormed)
        for (var index = 0; index < segment.Length; ++index)
          result.Add(units[segment.Start + index]);
      else
        result.AddRange(Encode(encoding, Replacement)!);

    return [.. result];
  }

  /// <summary>The code units of one scalar in an encoding, or <see langword="null"/> when the encoding has none for it.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <param name="scalar">The value, which may be no scalar value at all.</param>
  /// <returns>The units, or <see langword="null"/> for a surrogate, a value outside 0 to U+10FFFF, or a scalar above U+007F in ASCII or above U+00FF in Latin-1.</returns>
  public static ushort[]? Encode(TextEncoding encoding, long scalar) {
    if (!IsScalar(scalar))
      return null;

    var value = (int)scalar;
    return encoding switch {
      TextEncoding.Ascii => value < 0x80 ? [(ushort)value] : null,
      TextEncoding.Latin1 => value < 0x100 ? [(ushort)value] : null,
      TextEncoding.Utf8 => value switch {
        < 0x80 => [(ushort)value],
        < 0x800 => [(ushort)(0xC0 | (value >> 6)), (ushort)(0x80 | (value & 0x3F))],
        < 0x10000 => [(ushort)(0xE0 | (value >> 12)), (ushort)(0x80 | ((value >> 6) & 0x3F)), (ushort)(0x80 | (value & 0x3F))],
        _ => [(ushort)(0xF0 | (value >> 18)), (ushort)(0x80 | ((value >> 12) & 0x3F)), (ushort)(0x80 | ((value >> 6) & 0x3F)), (ushort)(0x80 | (value & 0x3F))]
      },
      _ => value < 0x10000 ? [(ushort)value] : [(ushort)(0xD800 + ((value - 0x10000) >> 10)), (ushort)(0xDC00 + ((value - 0x10000) & 0x3FF))]
    };
  }

  /// <summary>The code units of a sequence of scalars in an encoding.</summary>
  /// <param name="encoding">The encoding.</param>
  /// <param name="scalars">The scalars.</param>
  /// <returns>The units.</returns>
  /// <exception cref="ArgumentException">A value is no scalar the encoding has.</exception>
  public static ushort[] Encode(TextEncoding encoding, IEnumerable<int> scalars) {
    var units = new List<ushort>();
    foreach (var scalar in scalars)
      units.AddRange(Encode(encoding, scalar) ?? throw new ArgumentException($"U+{scalar:X4} is no scalar {TextEncodings.Name(encoding)} can encode.", nameof(scalars)));

    return [.. units];
  }

}
