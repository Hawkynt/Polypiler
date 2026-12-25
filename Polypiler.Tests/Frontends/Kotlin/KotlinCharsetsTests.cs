using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Bytes decoded into text and text encoded into bytes in UTF-8, US-ASCII and ISO-8859-1 by the Kotlin frontend
/// (#2920): what a snippet computes in the interpreter, with what <c>kotlinc</c> 2.4.21 on the JVM printed for the
/// same snippet - malformed input and unmappable characters replaced as the JDK's decoders and encoders do -; the
/// C#; and what is refused.
/// </summary>
[TestFixture]
public sealed class KotlinCharsetsTests {

  // b: the bytes of the numbers; u: the code units of a text in hexadecimal; x: the bytes in hexadecimal.
  private const string Helpers = "fun b(xs: IntArray): ByteArray { val a = ByteArray(xs.size); for (i in xs.indices) a[i] = xs[i].toByte(); return a }\n"
    + "fun u(s: String): String { var r = \"\"; for (c in s) r += \" \" + c.code.toString(16); return r.trim() }\n"
    + "fun x(a: ByteArray): String { var r = \"\"; for (v in a) r += \" \" + (v.toInt() and 0xFF).toString(16); return r.trim() }\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Helpers + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", Helpers + source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  private static string Decode(string bytes, string charset) => $"fun f(): String = u(b(intArrayOf({bytes})).toString(Charsets.{charset}))";

  private static string Encode(string units, string charset) => $"fun f(): String = x(String(charArrayOf({units})).toByteArray(Charsets.{charset}))";

  // Each expected text is what kotlinc printed for the same bytes.
  [TestCase("ascii", "0x41", "UTF_8", "41")]
  [TestCase("two bytes", "0xC3, 0xA9", "UTF_8", "e9")]
  [TestCase("three bytes", "0xE2, 0x82, 0xAC", "UTF_8", "20ac")]
  [TestCase("four bytes", "0xF0, 0x9F, 0x98, 0x80", "UTF_8", "d83d de00")]
  [TestCase("the largest code point", "0xF4, 0x8F, 0xBF, 0xBF", "UTF_8", "dbff dfff")]
  [TestCase("the last before the surrogates", "0xED, 0x9F, 0xBF", "UTF_8", "d7ff")]
  [TestCase("the first after the surrogates", "0xEE, 0x80, 0x80", "UTF_8", "e000")]
  [TestCase("a lone continuation", "0xBF, 0x41", "UTF_8", "fffd 41")]
  [TestCase("an overlong two", "0xC0, 0x80", "UTF_8", "fffd fffd")]
  [TestCase("an overlong three", "0xE0, 0x80, 0x80", "UTF_8", "fffd fffd fffd")]
  [TestCase("an overlong four", "0xF0, 0x80, 0x80, 0x80", "UTF_8", "fffd fffd fffd fffd")]
  [TestCase("above U+10FFFF", "0xF4, 0x90, 0x80, 0x80", "UTF_8", "fffd fffd fffd fffd")]
  [TestCase("a lead above F4", "0xF5, 0x80", "UTF_8", "fffd fffd")]
  [TestCase("no lead", "0xFF, 0xFE", "UTF_8", "fffd fffd")]
  [TestCase("cut short at the end", "0xF0, 0x90, 0x80", "UTF_8", "fffd")]
  [TestCase("cut short by a letter", "0xE0, 0xA0, 0x41", "UTF_8", "fffd 41")]
  [TestCase("cut short by a lead", "0xE1, 0x80, 0xC0", "UTF_8", "fffd fffd")]
  [TestCase("a surrogate", "0xED, 0xA0, 0x80", "UTF_8", "fffd")]
  [TestCase("a surrogate cut short", "0xED, 0xA0, 0x41", "UTF_8", "fffd 41")]
  [TestCase("a continuation too many", "0xC2, 0x80, 0x80", "UTF_8", "80 fffd")]
  [TestCase("a lone lead", "0xC2", "UTF_8", "fffd")]
  [TestCase("nothing", "", "UTF_8", "")]
  [TestCase("ascii above 7F", "0x41, 0xC3, 0xA9", "US_ASCII", "41 fffd fffd")]
  [TestCase("latin-1", "0x41, 0xC3, 0xFF", "ISO_8859_1", "41 c3 ff")]
  public void BytesDecoded_AreWhatTheJvmDecodes(string name, string bytes, string charset, string expected)
    => AssertComputes(Decode(bytes, charset), expected, name);

  [TestCase("ascii", "'A'", "UTF_8", "41")]
  [TestCase("two bytes", "'\\u00E9'", "UTF_8", "c3 a9")]
  [TestCase("three bytes", "'\\u20AC'", "UTF_8", "e2 82 ac")]
  [TestCase("a pair", "'\\uD83D', '\\uDE00'", "UTF_8", "f0 9f 98 80")]
  [TestCase("a lone high surrogate", "'x', '\\uD83D'", "UTF_8", "78 3f")]
  [TestCase("a lone low surrogate", "'\\uDC00', 'x'", "UTF_8", "3f 78")]
  [TestCase("a high surrogate before a pair", "'\\uD800', '\\uD800', '\\uDC00'", "UTF_8", "3f f0 90 80 80")]
  [TestCase("ascii above 7F", "'A', '\\u00E9', '\\u20AC'", "US_ASCII", "41 3f 3f")]
  [TestCase("a pair in ascii", "'\\uD800', '\\uD800', '\\uDC00'", "US_ASCII", "3f 3f")]
  [TestCase("latin-1", "'A', '\\u00E9', '\\u20AC'", "ISO_8859_1", "41 e9 3f")]
  [TestCase("a pair in latin-1", "'\\uD83D', '\\uDE00'", "ISO_8859_1", "3f")]
  public void TextEncoded_IsWhatTheJvmEncodes(string name, string units, string charset, string expected)
    => AssertComputes(Encode(units, charset), expected, name);

  [TestCase("String of bytes", "fun f(): String = u(String(b(intArrayOf(0x68, 0xC3, 0xA9))))", "68 e9")]
  [TestCase("String of bytes and a charset", "fun f(): String = u(String(b(intArrayOf(0x68, 0xC3, 0xA9)), Charsets.ISO_8859_1))", "68 c3 a9")]
  [TestCase("StandardCharsets", "fun f(): String = u(String(b(intArrayOf(0xC3, 0xA9)), java.nio.charset.StandardCharsets.UTF_8))", "e9")]
  [TestCase("decodeToString", "fun f(): String = u(b(intArrayOf(0xC3, 0xA9, 0x80)).decodeToString())", "e9 fffd")]
  [TestCase("toByteArray", "fun f(): String = x(\"h\\u00E9\".toByteArray())", "68 c3 a9")]
  [TestCase("encodeToByteArray", "fun f(): String = x(\"\\u20AC\".encodeToByteArray())", "e2 82 ac")]
  [TestCase("a round trip", "fun f(): String { val t = \"h\\u00E9 \\uD83D\\uDE00\"; return \"\" + (t.toByteArray(Charsets.UTF_8).toString(Charsets.UTF_8) == t) + \" \" + t.toByteArray().size }", "true 8")]
  public void TheDefaults_AreUtf8(string name, string source, string expected)
    => AssertComputes(source, expected, name);

  [Test]
  public void Charsets_RunInCSharp() {
    var module = Import("fun f(): String = u(b(intArrayOf(0x68, 0xC3, 0xA9, 0xED, 0xA0, 0x80, 0xF0, 0x9F, 0x98, 0x80, 0xE0, 0xA0, 0x41)).toString(Charsets.UTF_8)) + \"|\" + "
      + "x(\"h\\u00E9\\uD83D\\uDE00\\uD800\".toByteArray()) + \"|\" + u(b(intArrayOf(0x41, 0xE9)).toString(Charsets.US_ASCII)) + \"|\" + x(\"\\u00E9\\u20AC\".toByteArray(Charsets.ISO_8859_1))");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("68 e9 fffd d83d de00 fffd 41|68 c3 a9 f0 9f 98 80 3f|41 fffd|e9 3f"), text);
  }

  [TestCase("UTF-16", "fun f(): String = b(intArrayOf(0x41)).toString(Charsets.UTF_16)", "a charset other than")]
  [TestCase("a charset in a variable", "fun f(): String { val c = Charsets.UTF_8; return b(intArrayOf(0x41)).toString(c) }", "PLY1630")]
  [TestCase("a charset by name", "fun f(): String = String(b(intArrayOf(0x41)), charset(\"UTF-8\"))", "a charset other than")]
  [TestCase("a range of bytes", "fun f(): String = String(b(intArrayOf(0x41)), 0, 1)", "String of a range of bytes")]
  [TestCase("an int array", "fun f(): String = String(intArrayOf(0x41))", "String of a")]
  [TestCase("chars and a charset", "fun f(): String = String(charArrayOf('a'), Charsets.UTF_8)", "String of a")]
  public void ACharsetOutsideTheSubset_IsRefused(string name, string source, string expected)
    => Assert.That(Diagnostics(source), Does.Contain(expected), name);

  private static void AssertComputes(string source, string expected, string name) {
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty, name);
      Assert.That(IrInterpreter.Instantiate(module).Call("f", []), Is.EqualTo(expected), name);
    });
  }

}
