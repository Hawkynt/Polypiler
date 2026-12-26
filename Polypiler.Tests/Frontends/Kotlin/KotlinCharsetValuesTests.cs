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
/// Charsets as values, ranges of bytes and UTF-16 in the Kotlin frontend (#3374): a <c>java.nio.charset.Charset</c> in a
/// parameter, a variable, a property or a result, its name and its equality; <c>String(bytes, offset, length)</c> with
/// and without a charset; <c>UTF_16</c>, <c>UTF_16BE</c> and <c>UTF_16LE</c> with the JDK's byte order marks and
/// replacements. What a snippet computes in the interpreter, with what <c>kotlinc</c> 2.4.21 on JDK 27 printed for the
/// same snippet; the C#; and what is refused.
/// </summary>
[TestFixture]
public sealed class KotlinCharsetValuesTests {

  // b: the bytes of the numbers; u: the code units of a text in hexadecimal; x: the bytes in hexadecimal.
  private const string Helpers = "fun b(xs: IntArray): ByteArray { val a = ByteArray(xs.size); for (i in xs.indices) a[i] = xs[i].toByte(); return a }\n"
    + "fun u(s: String): String { var r = \"\"; for (c in s) r += \" \" + c.code.toString(16); return r.trim() }\n"
    + "fun x(a: ByteArray): String { var r = \"\"; for (v in a) r += \" \" + (v.toInt() and 0xFF).toString(16); return r.trim() }\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Helpers + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source) {
    var module = Import(source);
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
    return (string)IrInterpreter.Instantiate(module).Call("f", [])!;
  }

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", Helpers + source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  private static string Decode(string bytes, string charset) => $"fun f(): String = u(b(intArrayOf({bytes})).toString(Charsets.{charset}))";

  private static string Encode(string units, string charset) => $"fun f(): String = x(String(charArrayOf({units})).toByteArray(Charsets.{charset}))";

  // Each expected text is what kotlinc printed for the same bytes.
  [TestCase("big-endian without a mark", "0, 0x41, 0, 0x42", "UTF_16", "41 42")]
  [TestCase("a big-endian mark", "0xFE, 0xFF, 0, 0x41", "UTF_16", "41")]
  [TestCase("a little-endian mark", "0xFF, 0xFE, 0x41, 0", "UTF_16", "41")]
  [TestCase("a second mark is text", "0xFE, 0xFF, 0xFE, 0xFF, 0, 0x41", "UTF_16", "feff 41")]
  [TestCase("a second little-endian mark", "0xFF, 0xFE, 0xFF, 0xFE", "UTF_16", "feff")]
  [TestCase("a mark alone", "0xFF, 0xFE", "UTF_16", "")]
  [TestCase("nothing", "", "UTF_16", "")]
  [TestCase("one byte", "0xFE", "UTF_16", "fffd")]
  [TestCase("a mark and one byte", "0xFF, 0xFE, 0x41", "UTF_16", "fffd")]
  [TestCase("a mark kept in big-endian", "0xFE, 0xFF, 0, 0x41", "UTF_16BE", "feff 41")]
  [TestCase("a reversed mark in big-endian", "0xFF, 0xFE, 0x41, 0", "UTF_16BE", "fffe 4100")]
  [TestCase("a mark kept in little-endian", "0xFF, 0xFE, 0x41, 0", "UTF_16LE", "feff 41")]
  [TestCase("little-endian", "0x41, 0, 0x42, 0", "UTF_16LE", "41 42")]
  [TestCase("an odd byte at the end", "0, 0x41, 0", "UTF_16BE", "41 fffd")]
  [TestCase("a high surrogate before a letter", "0xD8, 0, 0, 0x41", "UTF_16BE", "fffd")]
  [TestCase("a lone low surrogate", "0xDC, 0, 0, 0x41", "UTF_16BE", "fffd 41")]
  [TestCase("a pair", "0xD8, 0x3D, 0xDE, 0", "UTF_16BE", "d83d de00")]
  [TestCase("a high surrogate at the end", "0xD8, 0x3D", "UTF_16BE", "fffd")]
  [TestCase("two high surrogates and a low one", "0xD8, 0, 0xD8, 0, 0xDC, 0", "UTF_16BE", "fffd fffd")]
  [TestCase("a pair cut short", "0xD8, 0, 0xDC", "UTF_16BE", "fffd")]
  [TestCase("a high surrogate before a letter, little-endian", "0, 0xD8, 0x41, 0", "UTF_16LE", "fffd")]
  [TestCase("a pair, little-endian", "0, 0xD8, 0, 0xDC", "UTF_16LE", "d800 dc00")]
  public void UtfSixteenBytes_DecodeAsTheJdkDecodes(string name, string bytes, string charset, string expected)
    => Assert.That(Run(Decode(bytes, charset)), Is.EqualTo(expected), name);

  [TestCase("with a mark", "'A', 'é', '\\uD83D', '\\uDE00'", "UTF_16", "fe ff 0 41 0 e9 d8 3d de 0")]
  [TestCase("big-endian", "'A', 'é', '\\uD83D', '\\uDE00'", "UTF_16BE", "0 41 0 e9 d8 3d de 0")]
  [TestCase("little-endian", "'A', 'é', '\\uD83D', '\\uDE00'", "UTF_16LE", "41 0 e9 0 3d d8 0 de")]
  [TestCase("no mark for nothing", "", "UTF_16", "")]
  [TestCase("a lone high surrogate", "'\\uD800', 'x'", "UTF_16BE", "ff fd 0 78")]
  [TestCase("a lone low surrogate, little-endian", "'x', '\\uDC00'", "UTF_16LE", "78 0 fd ff")]
  [TestCase("a lone surrogate with a mark", "'\\uD800'", "UTF_16", "fe ff ff fd")]
  [TestCase("a mark of the text", "'\\uFEFF', 'a'", "UTF_16", "fe ff fe ff 0 61")]
  [TestCase("low before high", "'\\uDC00', '\\uD800'", "UTF_16BE", "ff fd ff fd")]
  [TestCase("a high surrogate before a pair", "'\\uD800', '\\uD800', '\\uDC00'", "UTF_16BE", "ff fd d8 0 dc 0")]
  public void Text_EncodesInUtfSixteenAsTheJdkEncodes(string name, string units, string charset, string expected)
    => Assert.That(Run(Encode(units, charset)), Is.EqualTo(expected), name);

  [TestCase("a parameter and a range", "fun s(b: ByteArray, cs: java.nio.charset.Charset): String = String(b, 1, 2, cs)\nfun f(): String = u(s(b(intArrayOf(0x41, 0, 0x42, 0x43)), Charsets.UTF_16BE))", "42")]
  [TestCase("a name", "fun f(): String { val c: java.nio.charset.Charset = Charsets.UTF_8; return c.name() + \" \" + c + \" \" + Charsets.UTF_16LE.name() + \" \" + (c == Charsets.UTF_8) + \" \" + Charsets.US_ASCII.displayName() }", "UTF-8 UTF-8 UTF-16LE true US-ASCII")]
  [TestCase("a nullable charset", "fun g(cs: java.nio.charset.Charset?): String = if (cs == null) \"none\" else x(\"é\".toByteArray(cs))\nfun f(): String = g(null) + \" \" + g(java.nio.charset.StandardCharsets.ISO_8859_1) + \" \" + g(Charsets.UTF_16LE) + \" \" + g(Charsets.UTF_16)", "none e9 e9 0 fe ff 0 e9")]
  [TestCase("a property and equality", "class P(val cs: java.nio.charset.Charset) { fun d(b: ByteArray): String = String(b, cs) }\nfun f(): String = P(Charsets.UTF_16LE).d(b(intArrayOf(0x41, 0))) + \" \" + (Charsets.UTF_16 != Charsets.UTF_16BE) + \" \" + (Charsets.UTF_16 == java.nio.charset.StandardCharsets.UTF_16)", "A true true")]
  [TestCase("a result", "fun pick(a: ByteArray): java.nio.charset.Charset = if (a[0] == 0.toByte()) Charsets.UTF_16BE else Charsets.UTF_16LE\nfun f(): String { val be = b(intArrayOf(0, 0x41)); val le = b(intArrayOf(0x42, 0)); return String(be, pick(be)) + String(le, pick(le)) + \" \" + pick(be) + \" \" + be.toString(pick(le)).length }", "AB UTF-16BE 1")]
  [TestCase("each charset as a value", "fun f(): String { var r = \"\"; for (k in listOf(Charsets.UTF_8, Charsets.US_ASCII, Charsets.ISO_8859_1, Charsets.UTF_16, Charsets.UTF_16BE, Charsets.UTF_16LE)) r += k.name() + \"=\" + x(\"é\".toByteArray(k)) + \"/\" + u(String(\"é\".toByteArray(k), k)) + \" \"; return r.trim() }", "UTF-8=c3 a9/e9 US-ASCII=3f/3f ISO-8859-1=e9/e9 UTF-16=fe ff 0 e9/e9 UTF-16BE=0 e9/e9 UTF-16LE=e9 0/e9")]
  [TestCase("ranges with and without a charset", "fun f(): String = String(b(intArrayOf(0x41, 0x42, 0x43, 0x44)), 1, 2, Charsets.ISO_8859_1) + String(b(intArrayOf(0x41, 0x42, 0x43, 0x44)), 1, 2) + String(b(intArrayOf(1, 2)), 2, 0, Charsets.UTF_8).length", "BCBC0")]
  [TestCase("a range past the end", "fun f(): String = try { String(b(intArrayOf(1, 2)), 1, 2, Charsets.UTF_8) } catch (e: IndexOutOfBoundsException) { \"\" + e.message }", "Range [1, 1 + 2) out of bounds for length 2")]
  [TestCase("a range before the start", "fun f(): String = try { String(b(intArrayOf(1, 2)), -1, 1) } catch (e: IndexOutOfBoundsException) { \"\" + e.message }", "Range [-1, -1 + 1) out of bounds for length 2")]
  [TestCase("a range of a negative length", "fun f(): String = try { String(b(intArrayOf(1, 2)), 0, -1, Charsets.UTF_8) } catch (e: IndexOutOfBoundsException) { \"\" + e.message }", "Range [0, 0 + -1) out of bounds for length 2")]
  public void ACharsetValue_IsWhatKotlinDecodes(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  [Test]
  public void CharsetValues_RunInCSharp() {
    var module = Import("fun s(b: ByteArray, cs: java.nio.charset.Charset): String = String(b, 1, 2, cs)\n"
      + "fun f(): String = u(s(b(intArrayOf(0x41, 0, 0x42, 0x43)), Charsets.UTF_16BE)) + \" \" + x(\"A\\uD800\".toByteArray(Charsets.UTF_16)) + \" \" + u(String(b(intArrayOf(0xFF, 0xFE, 0x41, 0, 0xD8)), Charsets.UTF_16)) + \" \" + Charsets.UTF_16LE");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("42 fe ff 0 41 ff fd 41 fffd UTF-16LE"), text);
  }

  [TestCase("fun f(): String = x(\"a\".toByteArray(java.nio.charset.Charset.forName(\"UTF-8\")))", "Charset.forName")]
  [TestCase("fun f(): String = x(\"a\".toByteArray(charset(\"UTF-8\")))", "charset")]
  [TestCase("fun f(): String = x(\"a\".toByteArray(Charsets.UTF_32))", "UTF_32")]
  public void AnotherCharset_IsRefused(string source, string named)
    => Assert.That(Diagnostics(source), Does.Contain("PLY1630").And.Contain(named));

}
