// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;

namespace Polypiler.Core.IR;

/// <summary>
/// The string operations of the IR that a target's own library has no member for, written with the
/// ones it has: the strings of code units, the repetition of a string, the last index of a needle,
/// the first and last code unit, the replacement of the first occurrence, ECMA-262's <c>split</c>,
/// <c>padStart</c>, <c>padEnd</c> and <c>codePointAt</c>, and the trims of the two white-space sets of
/// <see cref="StringOperations"/>. A range or a position outside the string throws an
/// <see cref="IndexOutOfRangeException"/> and a negative count an <see cref="OverflowException"/>, as
/// the IR traps. Every search compares code units, never by culture.
/// </summary>
public static partial class HelperOperations {

  /// <summary>The white space of .NET's <c>char.IsWhiteSpace</c>, the set of <see cref="WhitespaceSet.DotNet"/>.</summary>
  private const string WhiteSpaceDotNet = "\u0009\u000A\u000B\u000C\u000D\u0020\u0085\u00A0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000";

  /// <summary>ECMA-262's WhiteSpace and LineTerminator, the set of <see cref="WhitespaceSet.Ecma"/>.</summary>
  private const string WhiteSpaceEcma = "\u0009\u000A\u000B\u000C\u000D\u0020\u00A0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF";

  /// <summary>The string of a range of code units of an array.</summary>
  /// <param name="units">The code units.</param>
  /// <param name="start">The first code unit of the range.</param>
  /// <param name="length">The number of code units.</param>
  /// <exception cref="IndexOutOfRangeException">The range does not lie in the array.</exception>
  public static string StringOfCodeUnits(ushort[] units, int start, int length) {
    if (start < 0 || length < 0 || start > units.Length - length)
      throw new IndexOutOfRangeException();

    var text = new char[length];
    for (var index = 0; index < length; ++index)
      text[index] = (char)units[start + index];

    return new string(text);
  }

  /// <summary>The string of every code unit of an array.</summary>
  /// <param name="units">The code units.</param>
  public static string StringOfAllCodeUnits(ushort[] units) {
    var text = new char[units.Length];
    for (var index = 0; index < units.Length; ++index)
      text[index] = (char)units[index];

    return new string(text);
  }

  /// <summary>A new array of the code units of a string.</summary>
  /// <param name="text">The string.</param>
  public static ushort[] StringToCodeUnits(string text) {
    var units = new ushort[text.Length];
    for (var index = 0; index < text.Length; ++index)
      units[index] = text[index];

    return units;
  }

  /// <summary>A string the given number of times, built by doubling.</summary>
  /// <param name="text">The string.</param>
  /// <param name="count">How often.</param>
  /// <exception cref="OverflowException">The count is negative.</exception>
  public static string StringRepeat(string text, int count) {
    if (count < 0)
      throw new OverflowException();

    var result = "";
    var piece = text;
    while (count > 0) {
      if ((count & 1) != 0)
        result += piece;

      count >>= 1;
      if (count > 0)
        piece += piece;
    }

    return result;
  }

  /// <summary>Whether a needle stands in a string at a start, which the caller has checked leaves room for it.</summary>
  private static bool StringMatchesAt(string text, int start, string needle) {
    for (var index = 0; index < needle.Length; ++index)
      if (text[start + index] != needle[index])
        return false;

    return true;
  }

  /// <summary>The last start at or before a position of a needle, as ECMA-262's <c>lastIndexOf</c> counts it.</summary>
  /// <param name="text">The string searched.</param>
  /// <param name="needle">The string sought.</param>
  /// <param name="from">The last start looked at.</param>
  /// <returns>The start, or -1.</returns>
  /// <exception cref="IndexOutOfRangeException">The position lies outside the string.</exception>
  public static int StringLastIndexOf(string text, string needle, int from) {
    if (from < 0 || from > text.Length)
      throw new IndexOutOfRangeException();

    for (var start = Math.Min(from, text.Length - needle.Length); start >= 0; --start)
      if (StringMatchesAt(text, start, needle))
        return start;

    return -1;
  }

  /// <summary>The last start of a needle; an empty one stands at the length.</summary>
  /// <param name="text">The string searched.</param>
  /// <param name="needle">The string sought.</param>
  /// <returns>The start, or -1.</returns>
  public static int StringLastIndexOfAll(string text, string needle) {
    for (var start = text.Length - needle.Length; start >= 0; --start)
      if (StringMatchesAt(text, start, needle))
        return start;

    return -1;
  }

  /// <summary>The last position at or before a position of a code unit.</summary>
  /// <param name="text">The string searched.</param>
  /// <param name="unit">The code unit sought.</param>
  /// <param name="from">The last position looked at.</param>
  /// <returns>The position, or -1.</returns>
  /// <exception cref="IndexOutOfRangeException">The position lies outside the string.</exception>
  public static int StringLastIndexOfUnit(string text, ushort unit, int from) {
    if (from < 0 || from > text.Length)
      throw new IndexOutOfRangeException();

    for (var index = Math.Min(from, text.Length - 1); index >= 0; --index)
      if (text[index] == unit)
        return index;

    return -1;
  }

  /// <summary>Whether a string begins with a code unit.</summary>
  /// <param name="text">The string.</param>
  /// <param name="unit">The code unit.</param>
  public static bool StringStartsWithUnit(string text, ushort unit) => text.Length != 0 && text[0] == unit;

  /// <summary>Whether a string ends with a code unit.</summary>
  /// <param name="text">The string.</param>
  /// <param name="unit">The code unit.</param>
  public static bool StringEndsWithUnit(string text, ushort unit) => text.Length != 0 && text[text.Length - 1] == unit;

  /// <summary>The first occurrence of a needle replaced; an empty needle stands at 0.</summary>
  /// <param name="text">The string.</param>
  /// <param name="needle">The string replaced.</param>
  /// <param name="replacement">What replaces it.</param>
  public static string StringReplaceFirst(string text, string needle, string replacement) {
    var at = text.IndexOf(needle, StringComparison.Ordinal);
    return at < 0 ? text : text.Substring(0, at) + replacement + text.Substring(at + needle.Length);
  }

  /// <summary>
  /// ECMA-262's <c>split</c> with a string: an empty separator splits between every two code units,
  /// and a limit that is not negative keeps the first parts only.
  /// </summary>
  /// <param name="text">The string split.</param>
  /// <param name="separator">The separator.</param>
  /// <param name="limit">The most parts kept, or a negative number for all.</param>
  public static string[] StringSplit(string text, string separator, int limit) {
    var parts = new List<string>();
    if (separator.Length == 0) {
      for (var index = 0; index < text.Length && (limit < 0 || parts.Count < limit); ++index)
        parts.Add(text.Substring(index, 1));

      return parts.ToArray();
    }

    var start = 0;
    var at = text.IndexOf(separator, StringComparison.Ordinal);
    while (at >= 0 && (limit < 0 || parts.Count < limit)) {
      parts.Add(text.Substring(start, at - start));
      start = at + separator.Length;
      at = text.IndexOf(separator, start, StringComparison.Ordinal);
    }

    if (limit < 0 || parts.Count < limit)
      parts.Add(text.Substring(start));

    return parts.ToArray();
  }

  /// <summary>A trim of the code units of a set at the start, the end or both.</summary>
  private static string StringTrimSet(string text, string set, bool start, bool end) {
    var first = 0;
    var last = text.Length;
    while (start && first < last && set.IndexOf(text[first]) >= 0)
      ++first;

    while (end && last > first && set.IndexOf(text[last - 1]) >= 0)
      --last;

    return text.Substring(first, last - first);
  }

  /// <summary>A trim of what <c>char.IsWhiteSpace</c> accepts, which <c>String.Trim()</c> trims from .NET Framework 4 on.</summary>
  /// <param name="text">The string.</param>
  /// <param name="start">Whether the start is trimmed.</param>
  /// <param name="end">Whether the end is trimmed.</param>
  public static string StringTrimDotNet(string text, bool start, bool end) => StringTrimSet(text, WhiteSpaceDotNet, start, end);

  /// <summary>A trim of ECMA-262's WhiteSpace and LineTerminator.</summary>
  /// <param name="text">The string.</param>
  /// <param name="start">Whether the start is trimmed.</param>
  /// <param name="end">Whether the end is trimmed.</param>
  public static string StringTrimEcma(string text, bool start, bool end) => StringTrimSet(text, WhiteSpaceEcma, start, end);

  /// <summary>
  /// ECMA-262's <c>padStart</c> and <c>padEnd</c>: the filler repeated up to the length, the last copy
  /// cut to fit; the string itself when it is as long or the filler is empty.
  /// </summary>
  /// <param name="text">The string.</param>
  /// <param name="length">The length padded to.</param>
  /// <param name="filler">What the padding repeats.</param>
  /// <param name="atStart">Whether the padding goes before the string.</param>
  public static string StringPad(string text, int length, string filler, bool atStart) {
    if (length <= text.Length || filler.Length == 0)
      return text;

    var missing = length - text.Length;
    var padding = filler;
    while (padding.Length < missing)
      padding += padding;

    padding = padding.Substring(0, missing);
    return atStart ? padding + text : text + padding;
  }

  /// <summary>ECMA-262's <c>codePointAt</c>: a pair of surrogates as its code point, any other code unit, a lone surrogate too, as itself.</summary>
  /// <param name="text">The string.</param>
  /// <param name="index">The position of the first code unit.</param>
  /// <exception cref="IndexOutOfRangeException">The position lies outside the string.</exception>
  public static int StringCodePointAt(string text, int index) {
    int high = text[index];
    if (high < 0xD800 || high > 0xDBFF || index + 1 >= text.Length)
      return high;

    int low = text[index + 1];
    return low < 0xDC00 || low > 0xDFFF ? high : ((high - 0xD800) << 10) + (low - 0xDC00) + 0x10000;
  }

}
