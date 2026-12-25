using System;
using System.Collections.Generic;

namespace Polypiler.Core.Backends.Go;

/// <content>
/// The helpers of searches in strings, their parts and their code points (#3053). A Go string holds valid
/// UTF-8, so what <c>strings</c> finds by bytes stands where the search by UTF-16 code units finds it: the
/// helpers only count the position anew, test it, and panic in place of half of a surrogate pair.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The name of the helper of the first position of a string in another, or -1; it calls <see cref="Utf16Length"/>.</summary>
  public const string IndexText = "plyIndexText";

  /// <summary>The name of the helper of the first position from a start on, which panics outside the string; it calls <see cref="Utf16Length"/>.</summary>
  public const string IndexTextFrom = "plyIndexTextFrom";

  /// <summary>The name of the helper of the last position of a string in another, or -1; it calls <see cref="Utf16Length"/>.</summary>
  public const string LastIndexText = "plyLastIndexText";

  /// <summary>The name of the helper of the last position up to a start, which panics outside the string; it calls <see cref="Utf16Length"/>.</summary>
  public const string LastIndexTextFrom = "plyLastIndexTextFrom";

  /// <summary>The name of the helper that replaces every occurrence of a string, which panics for an empty one.</summary>
  public const string ReplaceText = "plyReplaceText";

  /// <summary>The name of the helper of the first parts of a string, or all of them for a negative limit.</summary>
  public const string SplitText = "plySplitText";

  /// <summary>The name of the helper that tells whether ECMA-262 trims a character.</summary>
  public const string EcmaSpace = "plyEcmaSpace";

  /// <summary>The name of the helper of what is missing of a string up to a length; it calls <see cref="Utf16Length"/> and <see cref="Utf16Offset"/>.</summary>
  public const string Padding = "plyPadding";

  /// <summary>The name of the helper that fills a string up at its start; it calls <see cref="Padding"/>.</summary>
  public const string PadStart = "plyPadStart";

  /// <summary>The name of the helper that fills a string up at its end; it calls <see cref="Padding"/>.</summary>
  public const string PadEnd = "plyPadEnd";

  /// <summary>The name of the helper of ECMA-262's <c>codePointAt</c>, which panics outside the string.</summary>
  public const string CodePointAt = "plyCodePointAt";

  /// <summary>The name of the helper of the number of code units of the code point at an index; it calls <see cref="CodePointAt"/>.</summary>
  public const string CodePointUnits = "plyCodePointUnits";

  /// <summary>The name of the helper of the string of UTF-16 code units, which panics for half of a surrogate pair.</summary>
  public const string TextOfUnits = "plyTextOfUnits";

  /// <summary>The name of the helper of the string of a range of code units, which panics outside the array; it calls <see cref="TextOfUnits"/>.</summary>
  public const string TextOfUnitRange = "plyTextOfUnitRange";

  private static readonly Dictionary<string, string> _searches = new(StringComparer.Ordinal) {
    [IndexText] = """
      func plyIndexText(s, t string) int32 {
      	i := strings.Index(s, t)
      	if i < 0 {
      		return -1
      	}
      	return plyUTF16Len(s[:i])
      }
      """,
    // The first byte of a character is no 10xxxxxx; one of 0xF0 or more starts a surrogate pair. A start inside
    // a pair goes on behind it, where the first match can be.
    [IndexTextFrom] = """
      func plyIndexTextFrom(s, t string, from int32) int32 {
      	i := 0
      	var n int32
      	for i < len(s) && (n < from || s[i]&0xC0 == 0x80) {
      		if s[i]&0xC0 != 0x80 {
      			n++
      		}
      		if s[i] >= 0xF0 {
      			n++
      		}
      		i++
      	}
      	if from < 0 || n < from {
      		panic("index out of range")
      	}
      	if t == "" {
      		return from
      	}
      	j := strings.Index(s[i:], t)
      	if j < 0 {
      		return -1
      	}
      	return n + plyUTF16Len(s[i:i+j])
      }
      """,
    [LastIndexText] = """
      func plyLastIndexText(s, t string) int32 {
      	i := strings.LastIndex(s, t)
      	if i < 0 {
      		return -1
      	}
      	return plyUTF16Len(s[:i])
      }
      """,
    // The bytes up to the end of a match at the last character that starts at the position or before it.
    [LastIndexTextFrom] = """
      func plyLastIndexTextFrom(s, t string, from int32) int32 {
      	end := 0
      	var n int32
      	for i, r := range s {
      		if n > from {
      			break
      		}
      		end = i
      		n++
      		if r > 0xFFFF {
      			n++
      		}
      	}
      	if from < 0 || n < from {
      		panic("index out of range")
      	}
      	if t == "" {
      		return from
      	}
      	if n == from {
      		end = len(s)
      	}
      	if end += len(t); end > len(s) {
      		end = len(s)
      	}
      	i := strings.LastIndex(s[:end], t)
      	if i < 0 {
      		return -1
      	}
      	return plyUTF16Len(s[:i])
      }
      """,
    [ReplaceText] = """
      func plyReplaceText(s, t, by string) string {
      	if t == "" {
      		panic("invalid operation")
      	}
      	return strings.ReplaceAll(s, t, by)
      }
      """,
    // SplitN keeps the rest of the string in its last part. An empty separator makes a part of every character:
    // one of four bytes would be two halves.
    [SplitText] = """
      func plySplitText(s, t string, limit int32) []string {
      	parts := strings.Split(s, t)
      	if limit >= 0 && int(limit) < len(parts) {
      		parts = parts[:limit]
      	}
      	if t == "" {
      		for _, part := range parts {
      			if len(part) > 3 {
      				panic("half of a surrogate pair")
      			}
      		}
      	}
      	return parts
      }
      """,
    [EcmaSpace] = """
      func plyEcmaSpace(r rune) bool {
      	return r == 0xFEFF || r != 0x85 && unicode.IsSpace(r)
      }
      """,
    [Padding] = """
      func plyPadding(s string, length int32, filler string) string {
      	n := plyUTF16Len(s)
      	if length <= n || filler == "" {
      		return ""
      	}
      	n = length - n
      	filler = strings.Repeat(filler, int((n-1)/plyUTF16Len(filler)+1))
      	return filler[:plyUTF16Offset(filler, n)]
      }
      """,
    [PadStart] = """
      func plyPadStart(s string, length int32, filler string) string {
      	return plyPadding(s, length, filler) + s
      }
      """,
    [PadEnd] = """
      func plyPadEnd(s string, length int32, filler string) string {
      	return s + plyPadding(s, length, filler)
      }
      """,
    [CodePointAt] = """
      func plyCodePointAt(s string, i int32) int32 {
      	if i >= 0 {
      		for _, r := range s {
      			if i == 0 {
      				return r
      			}
      			i--
      			if r > 0xFFFF {
      				if i == 0 {
      					return 0xDC00 + (r-0x10000)&0x3FF
      				}
      				i--
      			}
      		}
      	}
      	panic("index out of range")
      }
      """,
    [CodePointUnits] = """
      func plyCodePointUnits(s string, i int32) int32 {
      	if plyCodePointAt(s, i) > 0xFFFF {
      		return 2
      	}
      	return 1
      }
      """,
    [TextOfUnits] = """
      func plyTextOfUnits(units []uint16) string {
      	text := make([]byte, 0, len(units))
      	for i := 0; i < len(units); i++ {
      		r := rune(units[i])
      		if r >= 0xD800 && r <= 0xDFFF {
      			i++
      			if r > 0xDBFF || i == len(units) || units[i]&0xFC00 != 0xDC00 {
      				panic("half of a surrogate pair")
      			}
      			r = 0x10000 + (r-0xD800)<<10 + rune(units[i]) - 0xDC00
      		}
      		text = utf8.AppendRune(text, r)
      	}
      	return string(text)
      }
      """,
    [TextOfUnitRange] = """
      func plyTextOfUnitRange(units []uint16, start, length int32) string {
      	if start < 0 || length < 0 || int(length) > len(units)-int(start) {
      		panic("index out of range")
      	}
      	return plyTextOfUnits(units[start : start+length])
      }
      """
  };

}
