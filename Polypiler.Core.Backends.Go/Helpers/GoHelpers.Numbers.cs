using System;
using System.Collections.Generic;

namespace Polypiler.Core.Backends.Go;

/// <content>
/// The helpers of numbers read from text and of .NET's text of a floating-point number (#3734), by the rules of
/// <c>docs/reference/number-text.md</c>. Go's <c>strconv</c> computes, but its grammar is another one: it takes
/// <c>0x1p-2</c>, <c>inf</c> and no blank, and reports a number out of range before a letter behind it. So the
/// form of the text is tested first.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The text of the panic of a text that is no number.</summary>
  public const string InvalidFormat = "invalid format";

  /// <summary>The text of the panic of a text that names no member of an enum.</summary>
  public const string UnknownName = "unknown name";

  /// <summary>The name of the helper of .NET's text of a floating-point number, of 64 or 32 bits.</summary>
  public const string FormatDotNet = "plyFormatDotNet";

  /// <summary>The name of the helper of Visual Basic's text of a number (#4560): 15 significant digits of a <c>Double</c>, 7 of a <c>Single</c>, and the decimal separator.</summary>
  public const string FormatVisualBasic = "plyFormatVisualBasic";

  /// <summary>The name of the helper of .NET's <c>Math.Round</c> of a <c>double</c> to a number of digits, by the function that rounds to an integer (#4561).</summary>
  public const string RoundDigits = "plyRoundDigits";

  /// <summary>The name of the helper of <see cref="RoundDigits"/> for a <c>float</c>.</summary>
  public const string RoundSingleDigits = "plyRoundDigits32";

  /// <summary>The name of the helper that takes the blanks around a number away that .NET allows.</summary>
  public const string NumberTrimmed = "plyTrimNumber";

  /// <summary>The name of the helper of the sign and the digits of an integer's text, <c>""</c> for any other text; it calls <see cref="NumberTrimmed"/>.</summary>
  public const string Digits = "plyDigits";

  /// <summary>The name of the helper of .NET's <c>Parse</c> of a signed integer; it calls <see cref="Digits"/>.</summary>
  public const string ParseSigned = "plyParseInt";

  /// <summary>The name of the helper of .NET's <c>Parse</c> of an unsigned integer; it calls <see cref="Digits"/>.</summary>
  public const string ParseUnsigned = "plyParseUint";

  /// <summary>The name of the helper of the length of the decimal literal a text begins with, 0 without one.</summary>
  public const string DecimalLength = "plyDecimalLen";

  /// <summary>The name of the helper of .NET's <c>Parse</c> of a floating-point number of 64 or 32 bits; it calls <see cref="NumberTrimmed"/> and <see cref="DecimalLength"/>.</summary>
  public const string ParseReal = "plyParseFloat";

  /// <summary>The name of the helper of ECMA-262's <c>StringToNumber</c> (§7.1.4.1.1); it calls <see cref="EcmaSpace"/>, <see cref="EcmaDigit"/>, <see cref="ParseIntEcma"/> and <see cref="DecimalLength"/>.</summary>
  public const string ParseNumberEcma = "plyParseNumberEcma";

  /// <summary>The name of the helper of ECMA-262's <c>parseFloat</c> (§19.2.4); it calls <see cref="EcmaSpace"/> and <see cref="DecimalLength"/>.</summary>
  public const string ParseFloatEcma = "plyParseFloatEcma";

  /// <summary>The name of the helper of a character in the upper case .NET ignores the case by.</summary>
  public const string UpperRune = "plyUpperRune";

  private static readonly Dictionary<string, string> _numbers = new(StringComparer.Ordinal) {
    // The exponent of the first digit decides, and that of 1e-4, 1e9 and 1e17 is the one of their shortest digits:
    // the single next to 0.0001 is below it as a double. Go pads an exponent to two digits, as .NET does.
    [FormatDotNet] = """
      func plyFormatDotNet(x float64, bits int) string {
      	if math.IsInf(x, 0) {
      		if x < 0 {
      			return "-Infinity"
      		}
      		return "Infinity"
      	}
      	least, most := 1e-4, 1e17
      	if bits == 32 {
      		least, most = float64(float32(1e-4)), 1e9
      	}
      	if a := math.Abs(x); a != 0 && (a < least || a >= most) {
      		return strings.Replace(strconv.FormatFloat(x, 101, -1, bits), "e", "E", 1)
      	}
      	return strconv.FormatFloat(x, 102, -1, bits)
      }
      """,
    // strconv rounds the exact value to the digits, a tie to the even one, and pads an exponent to two digits, as oleaut32 does.
    [FormatVisualBasic] = """
      func plyFormatVisualBasic(x float64, precision int, point string) string {
      	switch {
      	case x != x:
      		return "-1.#IND"
      	case math.IsInf(x, 1):
      		return "1.#INF"
      	case math.IsInf(x, -1):
      		return "-1.#INF"
      	case x == 0:
      		return "0"
      	}
      	sign := ""
      	if x < 0 {
      		sign = "-"
      	}
      	digits, power, _ := strings.Cut(strconv.FormatFloat(math.Abs(x), 101, precision-1, 64), "e")
      	digits = strings.TrimRight(strings.Replace(digits, ".", "", 1), "0")
      	first, _ := strconv.Atoi(power)
      	switch behind := len(digits) - 1 - first; {
      	case first >= precision || behind > precision:
      		if len(digits) > 1 {
      			digits = digits[:1] + point + digits[1:]
      		}
      		return sign + digits + "E" + power
      	case first < 0:
      		return sign + "0" + point + strings.Repeat("0", -first-1) + digits
      	case behind <= 0:
      		return sign + digits + strings.Repeat("0", -behind)
      	}
      	return sign + digits[:first+1] + point + digits[first+1:]
      }
      """,
    [RoundDigits] = """
      func plyRoundDigits(x float64, digits int32, round func(float64) float64) float64 {
      	if digits < 0 || digits > 15 {
      		panic("argument out of range")
      	}
      	if math.Abs(x) < 1e16 {
      		power := math.Pow10(int(digits))
      		x = round(x*power) / power
      	}
      	return x
      }
      """,
    [RoundSingleDigits] = """
      func plyRoundDigits32(x float32, digits int32, round func(float64) float64) float32 {
      	if digits < 0 || digits > 6 {
      		panic("argument out of range")
      	}
      	if math.Abs(float64(x)) < 1e8 {
      		power := float32(math.Pow10(int(digits)))
      		x = float32(round(float64(x*power))) / power
      	}
      	return x
      }
      """,
    [NumberTrimmed] = """
      func plyTrimNumber(s string) string {
      	return strings.Trim(strings.TrimRight(s, "\x00"), "\t\n\v\f\r ")
      }
      """,
    [Digits] = """
      func plyDigits(s string) string {
      	s = plyTrimNumber(s)
      	i := 0
      	if s != "" && (s[0] == 43 || s[0] == 45) {
      		i = 1
      	}
      	if i == len(s) {
      		return ""
      	}
      	for ; i < len(s); i++ {
      		if s[i] < 48 || s[i] > 57 {
      			return ""
      		}
      	}
      	return s
      }
      """,
    [ParseSigned] = """
      func plyParseInt(s string, bits int) int64 {
      	s = plyDigits(s)
      	if s == "" {
      		panic("invalid format")
      	}
      	n, err := strconv.ParseInt(s, 10, bits)
      	if err != nil {
      		panic("integer overflow")
      	}
      	return n
      }
      """,
    [ParseUnsigned] = """
      func plyParseUint(s string, bits int) uint64 {
      	s = plyDigits(s)
      	if s == "" {
      		panic("invalid format")
      	}
      	n, err := strconv.ParseUint(strings.TrimLeft(s, "+-"), 10, bits)
      	if err != nil || n != 0 && s[0] == 45 {
      		panic("integer overflow")
      	}
      	return n
      }
      """,
    // An exponent without a digit does not belong to the literal. A group separator stands behind a digit in front of the point.
    [DecimalLength] = """
      func plyDecimalLen(s string, grouped bool) int {
      	i, digits := 0, 0
      	if s != "" && (s[0] == 43 || s[0] == 45) {
      		i++
      	}
      	for ; i < len(s) && (s[i]-48 < 10 || grouped && digits > 0 && s[i] == 44); i++ {
      		digits++
      	}
      	if i < len(s) && s[i] == 46 {
      		for i++; i < len(s) && s[i]-48 < 10; i++ {
      			digits++
      		}
      	}
      	if digits == 0 {
      		return 0
      	}
      	if i < len(s) && s[i]|32 == 101 {
      		j := i + 1
      		if j < len(s) && (s[j] == 43 || s[j] == 45) {
      			j++
      		}
      		for ; j < len(s) && s[j]-48 < 10; j++ {
      			i = j + 1
      		}
      	}
      	return i
      }
      """,
    [ParseReal] = """
      func plyParseFloat(s string, bits int) float64 {
      	text := plyTrimNumber(s)
      	if n := plyDecimalLen(text, true); n > 0 && n == len(text) {
      		x, _ := strconv.ParseFloat(strings.ReplaceAll(text, ",", ""), bits)
      		return x
      	}
      	text = strings.TrimSpace(s)
      	sign := 1
      	if text != "" && (text[0] == 43 || text[0] == 45) {
      		sign = 44 - int(text[0])
      		text = text[1:]
      	}
      	if strings.EqualFold(text, "Infinity") {
      		return math.Inf(sign)
      	}
      	if strings.EqualFold(text, "NaN") {
      		return math.NaN()
      	}
      	panic("invalid format")
      }
      """,
    [ParseNumberEcma] = """
      func plyParseNumberEcma(s string) float64 {
      	s = strings.TrimFunc(s, plyEcmaSpace)
      	if s == "" {
      		return 0
      	}
      	if n := plyDecimalLen(s, false); n == len(s) || s == "Infinity" || s == "+Infinity" || s == "-Infinity" {
      		x, _ := strconv.ParseFloat(s, 64)
      		return x
      	}
      	if len(s) < 3 || s[0] != 48 {
      		return math.NaN()
      	}
      	var radix int32
      	switch s[1] | 32 {
      	case 98:
      		radix = 2
      	case 111:
      		radix = 8
      	case 120:
      		radix = 16
      	}
      	s = s[2:]
      	for i := 0; i < len(s); i++ {
      		if plyEcmaDigit(s[i]) >= radix {
      			return math.NaN()
      		}
      	}
      	return plyParseIntEcma(s, radix)
      }
      """,
    [ParseFloatEcma] = """
      func plyParseFloatEcma(s string) float64 {
      	s = strings.TrimLeftFunc(s, plyEcmaSpace)
      	if n := plyDecimalLen(s, false); n > 0 {
      		x, _ := strconv.ParseFloat(s[:n], 64)
      		return x
      	}
      	if strings.HasPrefix(s, "-Infinity") {
      		return math.Inf(-1)
      	}
      	if strings.HasPrefix(s, "Infinity") || strings.HasPrefix(s, "+Infinity") {
      		return math.Inf(1)
      	}
      	return math.NaN()
      }
      """,
    // .NET compares these two with themselves alone, where Unicode has I and S for them.
    [UpperRune] = """
      func plyUpperRune(r rune) rune {
      	if r == 0x131 || r == 0x17F {
      		return r
      	}
      	return unicode.ToUpper(r)
      }
      """
  };

}
