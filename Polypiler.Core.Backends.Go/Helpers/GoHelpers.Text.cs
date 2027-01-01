using System;
using System.Collections.Generic;

namespace Polypiler.Core.Backends.Go;

/// <content>
/// The helpers of text and of ECMA-262's numbers (#2933). A string of the IR is a sequence of UTF-16 code
/// units, a Go <c>string</c> holds the same text in UTF-8: a length and a position are counted anew.
/// The subset <see cref="Syntax.GoSyntaxReader"/> reads has no rune literals, so a character is its number.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The name of the helper of the number of UTF-16 code units of a string.</summary>
  public const string Utf16Length = "plyUTF16Len";

  /// <summary>The name of the helper of the UTF-16 code unit at an index, which panics outside the string.</summary>
  public const string CodeUnitAt = "plyCodeUnitAt";

  /// <summary>The name of the helper of ECMA-262's <c>Number::toString</c> (§6.1.6.1.20).</summary>
  public const string FormatEcma = "plyFormatEcma";

  /// <summary>The name of the helper of zeros between the sign of a number's text and its digits, up to a number of digits (#3073).</summary>
  public const string PadZeros = "plyPadZeros";

  /// <summary>The name of the helper of ECMA-262's <c>toFixed</c> (§21.1.3.3); it calls <see cref="FormatEcma"/>.</summary>
  public const string FixedEcma = "plyFixedEcma";

  /// <summary>The name of the helper of .NET's format <c>F&lt;n&gt;</c>; it calls <see cref="FormatEcma"/>, whose infinities have .NET's names.</summary>
  public const string FixedDotNet = "plyFixedDotNet";

  /// <summary>The name of the helper of ECMA-262's <c>parseInt</c> (§19.2.5), the radix 0 where none is given.</summary>
  public const string ParseIntEcma = "plyParseIntEcma";

  /// <summary>The name of the helper of the value of a digit of up to radix 36, 36 for anything else; <see cref="ParseIntEcma"/> calls it.</summary>
  public const string EcmaDigit = "plyEcmaDigit";

  /// <summary>The name of the helper of ECMA-262's <c>ToInt32</c> (§7.1.6); it calls <see cref="ToInt32Far"/>.</summary>
  public const string ToInt32 = "plyToInt32";

  /// <summary>The name of the helper of <see cref="ToInt32"/> for the numbers no <c>int64</c> holds.</summary>
  public const string ToInt32Far = "plyToInt32Far";

  /// <summary>The name of the helper of the equality of two strings that may both be <c>null</c> (#2965).</summary>
  public const string EqualText = "plyEqualText";

  /// <summary>The name of the helper of a new array of strings that may be <c>null</c>, each the empty string: they share one, which no pointer writes (#3123).</summary>
  public const string EmptyTexts = "plyEmptyTexts";

  /// <summary>The name of the helper of a new array whose elements all hold one value, which a new array of a union holds (#3015); it is generic, as every Go of the profiles is.</summary>
  public const string Filled = "plyFilled";

  /// <summary>The name of the helper of the byte at which a number of UTF-16 code units ends, which panics inside a surrogate pair and behind the string (#2994).</summary>
  public const string Utf16Offset = "plyUTF16Offset";

  /// <summary>The name of the helper of the code units of a string from a start on; it calls <see cref="Utf16Offset"/>.</summary>
  public const string SubstringFrom = "plySubstringFrom";

  /// <summary>The name of the helper of a range of the code units of a string; it calls <see cref="Utf16Offset"/>.</summary>
  public const string Substring = "plySubstring";

  /// <summary>The name of the helper of a string a number of times, which panics for a negative one.</summary>
  public const string Repeat = "plyRepeat";

  /// <summary>The name of the helper of the string of one UTF-16 code unit, which panics for half of a surrogate pair.</summary>
  public const string UnitText = "plyUnitText";

  /// <summary>The name of the helper of the order of two strings by their UTF-16 code units.</summary>
  public const string CompareText = "plyCompareText";

  /// <summary>The name of the helper of a string whose characters are the UTF-16 code units of another, each half of a surrogate pair moved out of the way, for a pattern of code units (#4689).</summary>
  public const string SplitPairs = "plySplitPairs";

  private static readonly Dictionary<string, string> _text = new(StringComparer.Ordinal) {
    [EqualText] = """
      func plyEqualText(a, b *string) bool {
      	if a == nil || b == nil {
      		return a == b
      	}
      	return *a == *b
      }
      """,
    [EmptyTexts] = """
      func plyEmptyTexts(n int32) []*string {
      	a := make([]*string, n)
      	empty := &[]string{""}[0]
      	for i := range a {
      		a[i] = empty
      	}
      	return a
      }
      """,
    [Filled] = """
      func plyFilled[T any](n int32, value T) []T {
      	a := make([]T, n)
      	for i := range a {
      		a[i] = value
      	}
      	return a
      }
      """,
    [Utf16Length] = """
      func plyUTF16Len(s string) int32 {
      	var n int32
      	for _, r := range s {
      		n++
      		if r > 0xFFFF {
      			n++
      		}
      	}
      	return n
      }
      """,
    // A character of four bytes starts with 0xF0 or more. Each is split, so nothing else of the result is at
    // U+10D800 to U+10DFFF, where the halves go.
    [SplitPairs] = """
      // plySplitPairs gives s with each character above U+FFFF as the two halves of its surrogate pair, a
      // half as the character 0x100000 above it.
      func plySplitPairs(s string) string {
      	for i := 0; i < len(s); i++ {
      		if s[i] < 0xF0 {
      			continue
      		}
      		units := make([]rune, 0, len(s))
      		for _, r := range s {
      			if r > 0xFFFF {
      				high, low := utf16.EncodeRune(r)
      				units = append(units, high+0x100000, low+0x100000)
      			} else {
      				units = append(units, r)
      			}
      		}
      		return string(units)
      	}
      	return s
      }
      """,
    [CodeUnitAt] = """
      func plyCodeUnitAt(s string, i int32) uint16 {
      	if i >= 0 {
      		for _, r := range s {
      			if r <= 0xFFFF {
      				if i == 0 {
      					return uint16(r)
      				}
      				i--
      				continue
      			}
      			if i == 0 {
      				return uint16(0xD800 + (r-0x10000)>>10)
      			}
      			if i == 1 {
      				return uint16(0xDC00 + (r-0x10000)&0x3FF)
      			}
      			i -= 2
      		}
      	}
      	panic("index out of range")
      }
      """,
    // Go's conversion and its range over a string put U+FFFD in place of half a surrogate pair, silently: a
    // string that would hold one panics. The first loop passes the ASCII most strings consist of.
    [Utf16Offset] = """
      func plyUTF16Offset(s string, n int32) int {
      	if n < 0 {
      		panic("index out of range")
      	}
      	i := 0
      	for n > 0 && i < len(s) && s[i] < 128 {
      		i++
      		n--
      	}
      	if n == 0 {
      		return i
      	}
      	for j, r := range s[i:] {
      		if n == 0 {
      			return i + j
      		}
      		n--
      		if r > 0xFFFF {
      			if n == 0 {
      				panic("half of a surrogate pair")
      			}
      			n--
      		}
      	}
      	if n > 0 {
      		panic("index out of range")
      	}
      	return len(s)
      }
      """,
    [SubstringFrom] = """
      func plySubstringFrom(s string, start int32) string {
      	return s[plyUTF16Offset(s, start):]
      }
      """,
    [Substring] = """
      func plySubstring(s string, start, length int32) string {
      	s = s[plyUTF16Offset(s, start):]
      	return s[:plyUTF16Offset(s, length)]
      }
      """,
    [Repeat] = """
      func plyRepeat(s string, n int32) string {
      	if n < 0 {
      		panic("integer overflow")
      	}
      	return strings.Repeat(s, int(n))
      }
      """,
    [UnitText] = """
      func plyUnitText(u uint16) string {
      	if u >= 0xD800 && u <= 0xDFFF {
      		panic("half of a surrogate pair")
      	}
      	return string(rune(u))
      }
      """,
    // The bytes of UTF-8 order text by code points. UTF-16 differs where one string has a character above
    // U+FFFF, whose first byte is 0xF0 or more, and the other one from U+E000 on, whose first byte is 0xEE or 0xEF.
    [CompareText] = """
      func plyCompareText(a, b string) int32 {
      	for i := 0; i < len(a) && i < len(b); i++ {
      		x, y := a[i], b[i]
      		if x == y {
      			continue
      		}
      		if x >= 0xEE && y >= 0xEE && (x >= 0xF0) != (y >= 0xF0) {
      			x, y = y, x
      		}
      		if x < y {
      			return -1
      		}
      		return 1
      	}
      	if len(a) < len(b) {
      		return -1
      	}
      	if len(a) > len(b) {
      		return 1
      	}
      	return 0
      }
      """,
    // The shortest digits that read back, which Go and ECMA-262 agree on: 102 is the notation 'f', 101 'e',
    // whose exponent Go pads to two digits: a zero behind the sign, which is below 48, goes.
    [FormatEcma] = """
      func plyFormatEcma(x float64) string {
      	if x == 0 {
      		return "0"
      	}
      	if math.IsInf(x, 0) {
      		if x < 0 {
      			return "-Infinity"
      		}
      		return "Infinity"
      	}
      	if a := math.Abs(x); a < 1e-6 || a >= 1e21 {
      		s := strconv.FormatFloat(x, 101, -1, 64)
      		if n := len(s) - 2; s[n] == 48 && s[n-1] < 48 {
      			return s[:n] + s[n+1:]
      		}
      		return s
      	}
      	return strconv.FormatFloat(x, 102, -1, 64)
      }
      """,
    [PadZeros] = """
      func plyPadZeros(s string, n int) string {
      	if strings.HasPrefix(s, "-") {
      		return "-" + plyPadZeros(s[1:], n)
      	}
      	if len(s) >= n {
      		return s
      	}
      	return strings.Repeat("0", n-len(s)) + s
      }
      """,
    // Go rounds the exact value, a tie to the even digit, and ECMA-262 a tie to the larger magnitude. A tie has
    // exactly one digit more, which is a 5: x times 2 to the power of digits+1 is an odd integer, and the product
    // is exact. Where Go rounded one down, the digits of one more begin with its text, which ends in an even
    // digit: the next one up carries nothing.
    [FixedEcma] = """
      func plyFixedEcma(x float64, digits int) string {
      	if !(math.Abs(x) < 1e21) {
      		return plyFormatEcma(x)
      	}
      	if x == 0 {
      		x = 0
      	}
      	s := strconv.FormatFloat(x, 102, digits, 64)
      	if math.Abs(math.Mod(math.Ldexp(x, digits+1), 2)) == 1 && strings.HasPrefix(strconv.FormatFloat(x, 102, digits+1, 64), s) {
      		n := len(s) - 1
      		return s[:n] + string(rune(s[n]+1))
      	}
      	return s
      }
      """,
    [FixedDotNet] = """
      func plyFixedDotNet(x float64, digits int) string {
      	if math.IsInf(x, 0) {
      		return plyFormatEcma(x)
      	}
      	return strconv.FormatFloat(x, 102, digits, 64)
      }
      """,
    [EcmaDigit] = """
      func plyEcmaDigit(c byte) int32 {
      	if c >= 48 && c <= 57 {
      		return int32(c) - 48
      	}
      	if c |= 32; c >= 97 && c <= 122 {
      		return int32(c) - 87
      	}
      	return 36
      }
      """,
    // Ten digits of any radix are below 2^53 and exact. A radix that is a power of two keeps at least 59 bits of
    // the digits and the lowest of them set where one behind was, so that the conversion rounds to nearest, ties
    // to even, as the exact number would be. For the radices ECMA-262 leaves open the runs of 32-bit products are
    // V8's (NumberTextOperations.Approximated).
    [ParseIntEcma] = """
      func plyParseIntEcma(s string, radix int32) float64 {
      	if s != "" && (s[0] <= 32 || s[0] >= 128) {
      		s = strings.TrimLeft(s, "\t\n\v\f\r \u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000\ufeff")
      	}
      	negative := strings.HasPrefix(s, "-")
      	if negative || strings.HasPrefix(s, "+") {
      		s = s[1:]
      	}
      	if (radix == 0 || radix == 16) && (strings.HasPrefix(s, "0x") || strings.HasPrefix(s, "0X")) {
      		s = s[2:]
      		radix = 16
      	}
      	if radix == 0 {
      		radix = 10
      	}
      	if radix < 2 || radix > 36 {
      		return math.NaN()
      	}
      	n := 0
      	for n < len(s) && plyEcmaDigit(s[n]) < radix {
      		n++
      	}
      	if n == 0 {
      		return math.NaN()
      	}
      	s = s[:n]
      	x := 0.0
      	if n <= 10 || radix&(radix-1) == 0 {
      		var kept uint64
      		dropped := 0
      		for i := 0; i < n; i++ {
      			digit := uint64(plyEcmaDigit(s[i]))
      			if kept < 1<<58 {
      				kept = kept*uint64(radix) + digit
      				continue
      			}
      			dropped++
      			if digit != 0 {
      				kept |= 1
      			}
      		}
      		x = float64(kept)
      		if dropped > 0 {
      			x = math.Ldexp(x, dropped*bits.TrailingZeros32(uint32(radix)))
      		}
      	} else if radix == 10 {
      		x, _ = strconv.ParseFloat(s, 64)
      	} else {
      		s = strings.TrimLeft(s, "0")
      		for i := 0; i < len(s); {
      			var part uint32
      			scale := uint32(1)
      			for ; i < len(s) && scale*uint32(radix) <= 119304647; i++ {
      				part = part*uint32(radix) + uint32(plyEcmaDigit(s[i]))
      				scale *= uint32(radix)
      			}
      			x = float64(x*float64(scale)) + float64(part)
      		}
      	}
      	if negative {
      		return -x
      	}
      	return x
      }
      """,
    // Go leaves the conversion of a double outside the range of the integer to the implementation: inside
    // that of int64 it truncates, and int32 of an int64 keeps the low bits, which is the value modulo 2^32.
    // The compiler inlines a function up to a cost of 80, and this one is in every round of a cipher: it costs 73,
    // with the remainder inside 87. A call counts 57, or what the function called costs where that is inlined too,
    // so the other one has to stay above 80; it costs 119 (#3958).
    [ToInt32] = """
      func plyToInt32(x float64) int32 {
      	if x > -9223372036854775808 && x < 9223372036854775808 {
      		return int32(int64(x))
      	}
      	return plyToInt32Far(x)
      }
      """,
    [ToInt32Far] = """
      func plyToInt32Far(x float64) int32 {
      	if math.IsNaN(x) || math.IsInf(x, 0) {
      		return 0
      	}
      	return int32(int64(math.Mod(x, 4294967296)))
      }
      """
  };

}
