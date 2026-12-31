using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.String;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Numbers read from text and written to it for the Go backend (#3734), or rounded to digits (#4561): every numeric type of .NET with the texts
/// of the shared test design and what the grammar has of its own, and ECMA-262's grammars with what node gives.
/// </summary>
internal static class GoNumberTextCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    using System;
    using System.Globalization;

    public static class Numbers {
      public static sbyte SByte(string s) => sbyte.Parse(s, CultureInfo.InvariantCulture);
      public static byte Byte(string s) => byte.Parse(s, CultureInfo.InvariantCulture);
      public static short Short(string s) => short.Parse(s, CultureInfo.InvariantCulture);
      public static ushort UShort(string s) => ushort.Parse(s, CultureInfo.InvariantCulture);
      public static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);
      public static uint UInt(string s) => uint.Parse(s, CultureInfo.InvariantCulture);
      public static long Long(string s) => long.Parse(s, CultureInfo.InvariantCulture);
      public static ulong ULong(string s) => ulong.Parse(s, CultureInfo.InvariantCulture);
      public static double Double(string s) => double.Parse(s, CultureInfo.InvariantCulture);
      public static float Single(string s) => float.Parse(s, CultureInfo.InvariantCulture);

      public static string OfDouble(double x) => x.ToString(CultureInfo.InvariantCulture);
      public static string OfSingle(float x) => "<" + x.ToString(CultureInfo.InvariantCulture) + ">";
      public static int Unread(double[] all) { int wrong = 0; foreach (var x in all) if (double.Parse(OfDouble(x), CultureInfo.InvariantCulture) != x) ++wrong; return wrong; }
      public static int UnreadSingles(float[] all) { int wrong = 0; foreach (var x in all) if (float.Parse(x.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) != x) ++wrong; return wrong; }

      public static string Caught(string s) {
        try { return "read " + int.Parse(s, CultureInfo.InvariantCulture); }
        catch (FormatException) { return "format"; }
        catch (OverflowException) { return "overflow"; }
      }

      public static string CaughtReal(string s) {
        try { return "read " + double.Parse(s, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture); }
        catch (ArgumentException) { return "argument"; }
        catch (FormatException) { return "format"; }
      }

      public static string CaughtByBase(string s) {
        try { return "read " + byte.Parse(s, CultureInfo.InvariantCulture); }
        catch (ArithmeticException) { return "arithmetic"; }
        catch (Exception) { return "any"; }
      }

      public static double Rounded(double x, int digits) => Math.Round(x, digits);
      public static double RoundedAway(double x, int digits) => Math.Round(x, digits, MidpointRounding.AwayFromZero);
      public static double RoundedToZero(double x, int digits) => Math.Round(x, digits, MidpointRounding.ToZero);
      public static double RoundedDown(double x, int digits) => Math.Round(x, digits, MidpointRounding.ToNegativeInfinity);
      public static double RoundedUp(double x, int digits) => Math.Round(x, digits, MidpointRounding.ToPositiveInfinity);
      public static float RoundedSingle(float x, int digits) => MathF.Round(x, digits);
      public static float RoundedSingleAway(float x, int digits) => MathF.Round(x, digits, MidpointRounding.AwayFromZero);
      public static string RoundedCaught(double x, int digits) { try { return "rounded " + Math.Round(x, digits); } catch (ArgumentOutOfRangeException) { return "outside"; } }
    }
    """;

  /// <summary>What .NET's grammars have of their own beside the texts of the shared test design.</summary>
  private static readonly string[] _texts = [
    .. NumberTextModules.Texts,
    "1,,0", "1,", "1,.5", "1.5,0", "1.,5", "1,0e1", "1e1,0", "-,1", ",", "- 1", "+-1", "1-", "(1)", "1 \0\0", "1\0 ", "1\0x", "\0", "\0" + "1", " +12\t", "+", "-", "-00", "-0x", "\u00A01", "1\u00A0", "1\u2003",
    "\u00A0NaN\u0085", "+nan", "-nan", "+-nan", "-inFINity ", "+-Infinity", "Infinit", "inf", "- NaN", "NaN\0", "\u0130nfinity", "1e5 ", "1e5x", "0x1p-2", ".", "-.", "1.5.5",
    "127", "128", "-128", "32767", "32768", "-32768", "-32769", "65536", "-256", "+255", "-9223372036854775809", "-1x", "99999999999999999999999x", "99999999999999999999999\0", "-99999999999999999999999",
    "16777217", "16777217.000000001", "7.0064923216240853546186479164495806564013097093825788587e-46", "7.0064923216240853546186479164495806564013097093825788588e-46", "0e99999", "1e99999", "-1e99999", "1e-99999"
  ];

  /// <summary>The calls: every parse with every text, every number of the layout thresholds, the clauses.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] { "SByte", "Byte", "Short", "UShort", "Int", "UInt", "Long", "ULong", "Double", "Single", "Caught", "CaughtReal", "CaughtByBase" }
      .SelectMany(method => _texts.Distinct().Select(text => new PrototypeCall(method, [text]))),
    .. NumberTextModules.Doubles.Select(number => new PrototypeCall("OfDouble", [number])),
    .. NumberTextModules.Singles.Select(number => new PrototypeCall("OfSingle", [number])),
    .. new[] { MathF.BitDecrement(1e-4f), MathF.BitIncrement(1e-4f), MathF.BitDecrement(1e9f), MathF.BitIncrement(1e9f) }.Select(number => new PrototypeCall("OfSingle", [number])),
    .. new[] { Math.BitDecrement(1e-4), Math.BitIncrement(1e-4), Math.BitDecrement(1e17), Math.BitIncrement(1e17) }.Select(number => new PrototypeCall("OfDouble", [number]))
  ];

  /// <summary>The calls that round to digits (#4561), apart from <see cref="Calls"/>, which the JVM backend runs too beside roundings of its own.</summary>
  public static IReadOnlyList<PrototypeCall> RoundingCalls { get; } = [
    .. new[] { "Rounded", "RoundedAway", "RoundedToZero", "RoundedDown", "RoundedUp", "RoundedCaught" }.SelectMany(method => Numbers.SelectMany(number => new[] { -1, 0, 1, 2, 7, 15, 16 }.Select(digits => new PrototypeCall(method, [number, digits])))),
    .. new[] { "RoundedSingle", "RoundedSingleAway" }.SelectMany(method => Numbers.SelectMany(number => new[] { -1, 0, 2, 6, 7 }.Select(digits => new PrototypeCall(method, [(float)number, digits]))))
  ];

  /// <summary>Numbers to round to digits (#4561): ties, those next to the limits from which .NET leaves a number alone, and what is no number.</summary>
  private static double[] Numbers => [2.345, -2.345, 2.5, -0.5, 0.125, 1.005, 123456.789, -0.0, 1e-9, 1e16, Math.BitDecrement(1e16), 1e8, MathF.BitDecrement(1e8f), 1e300, double.NaN, double.PositiveInfinity, double.NegativeInfinity];

  /// <summary>Texts with what <c>Number</c> and <c>parseFloat</c> of node v22.24.0 give, a number that is not whole by its bits.</summary>
  private static readonly (string Text, string Number, string ParseFloat)[] _ecma = [
    ("", "0", "NaN"), (" ", "0", "NaN"), ("0", "0", "0"),
    ("-0", "f:8000000000000000", "f:8000000000000000"), ("+5", "5", "5"), ("12", "12", "12"),
    (" 12 ", "12", "12"), ("\u0009\u000a\u000b\u000c\u000d 7\u00a0", "7", "7"), ("\u00857", "NaN", "NaN"),
    ("\ufeff1\u2028", "1", "1"), (".5", "f:3fe0000000000000", "f:3fe0000000000000"), ("5.", "5", "5"),
    (".", "NaN", "NaN"), ("-", "NaN", "NaN"), ("+.e1", "NaN", "NaN"),
    ("1e3", "1000", "1000"), ("1E+3", "1000", "1000"), ("1.5e-3", "f:3f589374bc6a7efa", "f:3f589374bc6a7efa"),
    ("1e", "NaN", "1"), ("1e+", "NaN", "1"), ("e5", "NaN", "NaN"),
    ("12px", "NaN", "12"), ("-1.5.5", "NaN", "f:bff8000000000000"), ("--1", "NaN", "NaN"),
    ("1 2", "NaN", "1"), ("1,000", "NaN", "1"), ("1_000", "NaN", "1"),
    ("\u0663", "NaN", "NaN"), ("1\u0000", "NaN", "1"), ("0x1A", "26", "0"),
    ("0X1a", "26", "0"), ("0x", "NaN", "0"), ("0xg", "NaN", "0"),
    ("0x1p3", "NaN", "0"), ("-0x10", "NaN", "f:8000000000000000"), ("0o17", "15", "0"),
    ("0O8", "NaN", "0"), ("0b101", "5", "0"), ("0B102", "NaN", "0"),
    ("0b", "NaN", "0"), ("0z1", "NaN", "0"), ("0x20000000000001", "f:4340000000000000", "0"),
    ("0x20000000000003", "f:4340000000000002", "0"), ("0b1e1", "NaN", "0"), ("0005", "5", "5"),
    ("08", "8", "8"), ("Infinity", "f:7ff0000000000000", "f:7ff0000000000000"), ("-Infinity", "f:fff0000000000000", "f:fff0000000000000"),
    ("+Infinity", "f:7ff0000000000000", "f:7ff0000000000000"), (" Infinity ", "f:7ff0000000000000", "f:7ff0000000000000"), ("Infinityx", "NaN", "f:7ff0000000000000"),
    ("-Infinityx", "NaN", "f:fff0000000000000"), ("infinity", "NaN", "NaN"), ("inf", "NaN", "NaN"),
    ("NaN", "NaN", "NaN"), ("nan", "NaN", "NaN"), ("1e400", "f:7ff0000000000000", "f:7ff0000000000000"),
    ("-1e400", "f:fff0000000000000", "f:fff0000000000000"), ("-1e-400", "f:8000000000000000", "f:8000000000000000"), ("1e99999999999999999999", "f:7ff0000000000000", "f:7ff0000000000000"),
    ("0e99999999999999999999", "0", "0"), ("123456789012345678901234567890", "f:45f8ee90ff6c373e", "f:45f8ee90ff6c373e"), ("0.1", "f:3fb999999999999a", "f:3fb999999999999a"),
    ("9007199254740993", "f:4340000000000000", "f:4340000000000000"), ("9007199254740993.00000000000000000001", "f:4340000000000001", "f:4340000000000001"), ("1.7976931348623157e308", "f:7fefffffffffffff", "f:7fefffffffffffff"),
    ("1.7976931348623159e308", "f:7ff0000000000000", "f:7ff0000000000000"), ("2.4703282292062327e-324", "0", "0"), ("2.4703282292062328e-324", "f:0000000000000001", "f:0000000000000001")
  ];

  /// <summary>Every call of <c>tests/fixtures/prototype/numtext/parse.js</c> by these grammars with the value node gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> ScriptCalls { get; } = [
    .. _ecma.SelectMany(row => new[] { ("number", row.Number), ("plus", row.Number), ("float", row.ParseFloat) }
      .Select(given => (new PrototypeCall(given.Item1, [row.Text]), given.Item2)))
  ];

  /// <summary>The recorded doubles, or the singles as .NET's <c>float</c>, with the texts .NET wrote.</summary>
  public static (Array Numbers, string[] Texts) Recorded(bool singles) {
    var recorded = NumberTextModules.Vectors().Where(vector => vector.Kind == (singles ? "f32" : "f64")).ToList();
    return (singles ? recorded.Select(vector => BitConverter.UInt32BitsToSingle((uint)vector.Bits)).ToArray() : recorded.Select(vector => BitConverter.UInt64BitsToDouble(vector.Bits)).ToArray(),
      [.. recorded.Select(vector => vector.DotNet)]);
  }

}
