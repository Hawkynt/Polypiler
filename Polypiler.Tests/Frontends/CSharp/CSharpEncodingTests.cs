using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Texts of bytes, bytes of texts and trimming by a character (#4076, #4077), held against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpEncodingTests {

  private static readonly string[] _encodings = ["ASCII", "Latin1", "UTF8", "Unicode", "BigEndianUnicode"];

  private static string Source(string members) => $"using System; using System.Text; public static class Snippet {{ {members} }}";

  private static IrModule Agrees(string members, IEnumerable<object> arguments) {
    var module = PrototypeFixture.Import("Snippet.cs", Source(members));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(Source(members), false);
    Assert.Multiple(() => {
      foreach (var argument in arguments) {
        var call = new PrototypeCall("F", [argument]);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(SpanFixtures.Outcome(built.Method("F"), call)), argument is byte[] bytes ? Convert.ToHexString(bytes) : string.Join(" ", ((string)argument).Select(unit => ((int)unit).ToString("X4"))));
      }
    });
    return module;
  }

  // The bytes at the edges of the tables of the Unicode Standard: ASCII, continuations, every kind of lead byte, halves of surrogates.
  private static readonly byte[] _edges = [0x00, 0x41, 0x7F, 0x80, 0x8F, 0x90, 0x9F, 0xA0, 0xBF, 0xC1, 0xC2, 0xDF, 0xE0, 0xE1, 0xED, 0xEF, 0xF0, 0xF1, 0xF4, 0xF5, 0xFF, 0xD8, 0xDC];
  private static readonly char[] _units = ['\0', 'A', '\u007F', '\u0080', '\u00FF', '\u0100', '\u07FF', '\u0800', '\uD7FF', '\uD800', '\uDBFF', '\uDC00', '\uDFFF', '\uE000', '\uFFFD', '\uFFFF'];

  private static IEnumerable<object> Runs<T>(T[] of, int count) {
    var random = new Random(4051);
    yield return Array.Empty<T>();
    foreach (var first in of) {
      yield return new[] { first };
      foreach (var second in of)
        yield return new[] { first, second };
    }

    for (var i = 0; i < count; ++i)
      yield return Enumerable.Range(0, 3 + i % 6).Select(_ => of[random.Next(of.Length)]).ToArray();
  }

  private static IEnumerable<object> Texts() => Runs(_units, 600).Select(run => run is char[] units ? new string(units) : "");

  /// <summary>Test design 1 to 3: bytes, well formed or not, as text.</summary>
  [TestCaseSource(nameof(_encodings))]
  public void GetString_GivesTheTextOfDotNet(string encoding) => Agrees($"public static string F(byte[] b) => Encoding.{encoding}.GetString(b);", Runs(_edges, 1500));

  /// <summary>Test design 1 to 3: a text, well formed or not, as bytes.</summary>
  [TestCase("ASCII"), TestCase("UTF8"), TestCase("Unicode"), TestCase("BigEndianUnicode")]
  public void GetBytes_GivesTheBytesOfDotNet(string encoding) {
    Agrees($"public static byte[] F(string s) => Encoding.{encoding}.GetBytes(s);", Texts());
    Agrees($"public static int F(string s) => Encoding.{encoding}.GetByteCount(s);", Texts());
  }

  /// <summary>Test design 2: a part of an array, on, inside and outside its bounds, spans and tables.</summary>
  [TestCase("public static string F(byte[] b) => Encoding.ASCII.GetString(b, 1, b.Length - 1);")]
  [TestCase("public static string F(byte[] b) => Encoding.UTF8.GetString(b, 1, 2);")]
  [TestCase("public static string F(byte[] b) => Encoding.Latin1.GetString(b.AsSpan(1));")]
  [TestCase("public static string F(byte[] b) => Encoding.ASCII.GetString(b[..2]) + Encoding.ASCII.GetString(b.AsSpan()[2..]);")]
  [TestCase("private static readonly byte[] M = [0x50, 0x4B]; public static string F(byte[] b) => Encoding.ASCII.GetString(M) + b.Length;")]
  [TestCase("private static readonly byte[] M = [0x50, 0x4B, 3]; public static string F(byte[] b) => Encoding.ASCII.GetString(M, 0, 2) + Encoding.ASCII.GetString(b);")]
  [TestCase("public static string F(byte[] b) { ReadOnlySpan<byte> s = b; return Encoding.ASCII.GetString(s) + System.Text.Encoding.Unicode.GetString(b, 0, 2); }")]
  public void Part_IsTheTextOfItsBytes(string members) => Agrees(members, [new byte[] { 65, 66, 67, 200 }, new byte[] { 65, 66, 67 }, new byte[] { 65, 66 }, new byte[] { 65 }]);

  /// <summary>Test design 4: the bytes of a constant text are a table, whatever the encoding, and nothing is encoded at run time.</summary>
  [Test]
  public void ConstantText_IsATable([ValueSource(nameof(_encodings))] string encoding) {
    var module = Agrees($"private static readonly byte[] M = Encoding.{encoding}.GetBytes(\"RI\\u00e9\\u0141\"); public static int F(string s) => M[s.Length] + M.Length * 256;", ["", "a", "ab", "abc"]);
    Assert.That(module.Constants.Select(constant => constant.Name), Is.EqualTo(new[] { "M" }));
    Assert.That(module.Functions, Has.Count.EqualTo(1));
  }

  /// <summary>A module has one function per encoding it uses, under a name nothing else has.</summary>
  [Test]
  public void Function_IsAddedOnce() {
    var module = Agrees("public static int AsciiText(int n) => n; public static string F(byte[] b) => Encoding.ASCII.GetString(b) + Encoding.ASCII.GetString(b) + AsciiText(b.Length);", [new byte[] { 65 }]);
    Assert.That(module.Functions, Has.Count.EqualTo(3));
  }

  /// <summary>Test design 5: what is refused, by name.</summary>
  [TestCase("public static byte[] F(string s) => Encoding.Latin1.GetBytes(s);", "Encoding.Latin1.GetBytes of a text that is not constant")]
  [TestCase("public static int F(string s) => Encoding.Latin1.GetByteCount(s);", "Encoding.Latin1.GetByteCount of a text that is not constant")]
  [TestCase("public static byte[] F(char[] s) => Encoding.ASCII.GetBytes(s);", "Encoding.GetBytes")]
  [TestCase("public static int F(string s, byte[] b) => Encoding.ASCII.GetBytes(s, 0, 1, b, 0);", "Encoding.GetBytes")]
  [TestCase("public static string F(byte[] b) => Encoding.UTF32.GetString(b);", "Encoding.GetString")]
  [TestCase("public static unsafe string F(int n) { byte* p = stackalloc byte[4]; return Encoding.ASCII.GetString(p, 2); }", "")]
  [TestCase("public static string F(byte[] b) => Encoding.GetEncoding(437).GetString(b);", "Encoding.GetString")]
  public void Refused_ByName(string members, string named) => CSharpSourceAgreement.RequireRefusal(Source(members), named);

  /// <summary>Trimming by one character: none, some, all of the text, and another character inside.</summary>
  [TestCase("public static string F(string s) => s.TrimEnd('0') + '|';")]
  [TestCase("public static string F(string s) => s.TrimStart('0') + '|';")]
  [TestCase("public static string F(string s) => s.Trim('0') + '|';")]
  [TestCase("public static string F(string s) { var c = s.Length > 3 ? '0' : '1'; return s.Trim(c) + s.TrimEnd(c) + '|'; }")]
  [TestCase("private static int _n; private static char Next() { ++_n; return '0'; } public static string F(string s) { _n = 0; return s.TrimEnd(Next()) + _n; }")]
  public void Trim_TakesOneCharacter(string members) => Agrees(members, ["", "0", "00", "1", "010", "0010100", "100", "001", " 0 ", "11011"]);

  /// <summary>Trimming both ends by a character that a call gives is refused, as it would be evaluated twice.</summary>
  [TestCase("private static char Next() => '0'; public static string F(string s) => s.Trim(Next());")]
  [TestCase("public static string F(string s) => s.Trim('0', '1');")]
  public void Trim_ByMoreIsRefused(string members) => CSharpSourceAgreement.RequireRefusal(Source(members), "Trim");

}
