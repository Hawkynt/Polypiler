using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Texts read as an integer of base 2, 8 or 16, <c>Convert.ToUInt64(text, 16)</c> and its like (#3173). Held
/// against the C# compiler's build of the same source, the messages of the exceptions included.
/// </summary>
[TestFixture]
public sealed class CSharpRadixParserTests {

  private static readonly string[] _types = ["SByte", "Byte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64"];

  private static string Source(string members) => $"#nullable disable\nusing System; public static class Snippet {{ {members} }}";

  private static IrModule AgreesWithDotNet(string members, IEnumerable<object> arguments) {
    var module = PrototypeFixture.Import("Snippet.cs", Source(members));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(Source(members), false);
    Assert.Multiple(() => {
      foreach (var argument in arguments) {
        var call = new PrototypeCall("F", [argument]);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
      }
    });
    return module;
  }

  private static List<string> Parsers(IrModule module) => [.. module.Functions.Select(function => function.Name).Where(name => name.StartsWith("Parse"))];

  /// <summary>The value as text, or the class and the message of the exception.</summary>
  private static string Shown(string value) => $$"""
    public static string F(string s) {
      try { return "" + {{value}}; }
      catch (FormatException e) { return "format " + e.Message; }
      catch (OverflowException e) { return "overflow " + e.Message; }
      catch (ArgumentOutOfRangeException e) { return "range " + e.Message; }
      catch (ArgumentException e) { return "argument " + e.Message; }
    }
    """;

  /// <summary>The texts of a type in a base: its limits and what is just inside and outside them, the signs, the prefix, and what is no digit.</summary>
  private static IEnumerable<string> Texts(int radix) {
    foreach (var bits in new[] { 7, 8, 15, 16, 31, 32, 63, 64 }) {
      var limit = System.Numerics.BigInteger.One << bits;
      foreach (var value in new[] { limit - 1, limit, limit + 1 })
        yield return Digits(value, radix);
    }

    var full = Digits((System.Numerics.BigInteger.One << 64) - 1, radix);
    string[] others = [
      "", "0", "1", "00000000000000000000000000000000000000000000000000000000000000000000001", "-", "+", "-1", "+1", "+-1", "++1", " 1", "1 ", "1 1", "2", "7", "8", "9", "a", "f", "g", "A", "F", "G", "@", "`", "/", ":",
      "0x", "0X", "0x1", "0X1", "+0x1", "-0x1", "0x-1", "0x0x1", "x1", "00x1", "1x", "0b1", "1z", "z1", full + "z", full + "0", full + "0z", "\uff11", "1\u0161", "1\0", "_1", "1_0"
    ];
    foreach (var other in others)
      yield return other;
  }

  private static string Digits(System.Numerics.BigInteger value, int radix) {
    var digits = "";
    do {
      digits = "0123456789aBcDeF"[(int)(value % radix)] + digits;
      value /= radix;
    } while (value > 0);

    return digits;
  }

  /// <summary>Test design 1, 2 and 3: every type in every base, at the limits of each size, with signs, prefixes and what is no digit.</summary>
  [Test]
  public void Text_IsReadAsInDotNet([ValueSource(nameof(_types))] string type, [Values(2, 8, 16)] int radix) {
    var module = AgreesWithDotNet(Shown($"Convert.To{type}(s, {radix})"), Texts(radix));
    Assert.That(Parsers(module), Is.EqualTo(new[] { $"Parse{type}{radix switch { 2 => "Binary", 8 => "Octal", _ => "Hexadecimal" }}" }));
  }

  /// <summary>Test design 4: one private function for all calls of a type and base, under a name the source leaves free.</summary>
  [TestCase("public static ulong F(string s) => Convert.ToUInt64(s, 16) + Convert.ToUInt64(s + s, 16);", "ParseUInt64Hexadecimal")]
  [TestCase("private const int Base = 8; public static int F(string s) => Convert.ToInt32(s, Base) * Convert.ToInt32(s, 2 * 4);", "ParseInt32Octal")]
  [TestCase("public static long F(string s) => Convert.ToInt32(s, 2) + Convert.ToInt32(s, 16) + Convert.ToInt64(s, 16);", "ParseInt32Binary,ParseInt32Hexadecimal,ParseInt64Hexadecimal")]
  [TestCase("private static int ParseInt32Binary(string s) => Convert.ToInt32(s, 2) + 1; public static int F(string s) => ParseInt32Binary(s);", "ParseInt32Binary,ParseInt32Binary_2")]
  public void Function_IsAddedOnce(string members, string names) {
    var module = AgreesWithDotNet(members, ["1", "101", "11"]);
    Assert.That(string.Join(',', Parsers(module)), Is.EqualTo(names));
    Assert.That(module.Functions.Single(function => function.Name == names.Split(',')[^1]).IsPublic, Is.False);
  }

  /// <summary>Test design 1: parts of a constant text read into the rows of a field, as a table of round constants is written.</summary>
  [Test]
  public void TableOfText_IsReadByTheInitializer() => AgreesWithDotNet("""
    private static readonly string[] Hex = ["b1085bda1ecadae9ebcb2f81c0657c1f", "6fa3b58aa99d2f1a4fe39d460f70b5d7"];
    private static readonly ulong[][] Rows = Create();
    private static ulong[][] Create() {
      var result = new ulong[2][];
      for (var row = 0; row < result.Length; ++row) {
        result[row] = new ulong[2];
        var hex = Hex[row];
        for (var word = 0; word < 2; ++word)
          result[row][word] = Convert.ToUInt64(hex.Substring((1 - word) * 16, 16), 16);
      }
      return result;
    }
    public static ulong F(int n) => Rows[n >> 1][n & 1];
    """, [0, 1, 2, 3]);

  /// <summary>Test design 5: the C# written for the newest and the oldest profile compiles.</summary>
  [TestCase("net10.0"), TestCase("net2.0")]
  public void GeneratedCSharp_Compiles(string profile) {
    var target = CSharpProfile.Parse(profile);
    var sum = string.Join(" + ", _types.Select(type => $"(long)Convert.To{type}(s, 16)"));
    var module = PrototypeFixture.Import("Snippet.cs", Source($"public static long F(string s) => {sum} + Convert.ToInt32(s, 2) + Convert.ToInt64(s, 8);"));
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
  }

  /// <summary>Test design 6: another base, one that is no constant, and the overloads without a base are refused by name.</summary>
  [TestCase("Convert.ToInt32(s, 10)", "Convert.ToInt32(String, Int32) with a base other than the constant 2, 8 or 16")]
  [TestCase("Convert.ToInt32(s, 3)", "Convert.ToInt32(String, Int32) with a base other than the constant 2, 8 or 16")]
  [TestCase("(int)Convert.ToUInt64(s, s.Length)", "Convert.ToUInt64(String, Int32) with a base other than the constant 2, 8 or 16")]
  [TestCase("Convert.ToInt32(s)", "Convert.ToInt32")]
  [TestCase("Convert.ToInt32(s, null)", "Convert.ToInt32")]
  [TestCase("Convert.ToInt32(2.5)", "Convert.ToInt32")]
  public void OtherCall_IsRefusedByName(string value, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", Source($"public static int F(string s) => {value};"));
    Assert.That(result.Module, Is.Null);
    Assert.That((result.Diagnostics[0].Code, result.Diagnostics[0].Message), Is.EqualTo(("PLY1002", $"'{named}' is not supported yet")));
  }

}
