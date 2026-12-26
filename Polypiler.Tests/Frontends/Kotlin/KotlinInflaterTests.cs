using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>java.util.zip.Inflater</c> and <c>DataFormatException</c>, the first prelude of the runtime (ADR 1002, #3512): what a
/// snippet computes in the interpreter, with what <c>kotlinc</c> 2.4.21 on JDK 27 printed for the same code; the C#; that
/// the prelude stays out of a program that does not import it; and what is refused.
/// </summary>
[TestFixture]
public sealed class KotlinInflaterTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a)
    => Convert.ToString(IrInterpreter.InstantiateHosted(Import(source), new FixedHost([], new Dictionary<string, string>())).Call("f", [a]), CultureInfo.InvariantCulture) ?? "null";

  /// <summary>Feeds the input in chunks while the inflater needs input and writes what each call gives as <c>[…]</c>, then its state or its error and what a second call throws.</summary>
  private const string Harness = "import java.util.zip.DataFormatException\nimport java.util.zip.Inflater\n\nfun run(input: ByteArray, nowrap: Boolean, chunk: Int, size: Int): String {\n    val inflater = Inflater(nowrap)\n    val buffer = ByteArray(size)\n    var text = \"\"\n    var at = 0\n    var calls = 0\n    try {\n        while (!inflater.finished() && calls < 200) {\n            calls++\n            if (inflater.needsInput() && at < input.size) {\n                val n = minOf(chunk, input.size - at)\n                inflater.setInput(input, at, n)\n                at += n\n            }\n            val n = inflater.inflate(buffer)\n            text += \"[\"\n            for (k in 0 until n) text += buffer[k].toInt().toChar()\n            text += \"]\"\n            if (n == 0 && (inflater.needsDictionary() || inflater.needsInput() && at == input.size)) break\n        }\n        return text + \" fin=\" + inflater.finished() + \" need=\" + inflater.needsInput() + \" dict=\" + inflater.needsDictionary()\n    } catch (e: DataFormatException) {\n        val again = try { \"\" + inflater.inflate(buffer) } catch (f: DataFormatException) { \"again \" + f.message }\n        return text + \" DataFormatException \" + e.message + \" / \" + again\n    }\n}\n";

  private static string Bytes(string hex)
    => "byteArrayOf(" + string.Join(", ", Convert.FromHexString(hex).Select(value => ((sbyte)value).ToString(CultureInfo.InvariantCulture))) + ")";

  [TestCase("789ccb48cdc9c957c84090003a2e067d", false, 1000, 64, "[hello hello hello] fin=true need=true dict=false", TestName = "{m}(Hello)")]
  [TestCase("789ccb48cdc9c957c84090003a2e067d", false, 3, 4, "[][hel][lo ][hell][o he][llo][][] fin=true need=true dict=false", TestName = "{m}(HelloSmall)")]
  [TestCase("789ccb48cdc9c957c84090003a2e067d", false, 1, 1, "[][][][h][e][l][l][o][ ][h][e][l][l][o][ ][h][e][l][l][o][][][][] fin=true need=true dict=false", TestName = "{m}(HelloBytes)")]
  [TestCase("7801010300fcff616263024d0127", false, 1000, 64, "[abc] fin=true need=true dict=false", TestName = "{m}(Stored)")]
  [TestCase("7801010300fcff616263024d0127", false, 2, 2, "[][][][a][bc][][] fin=true need=true dict=false", TestName = "{m}(StoredSmall)")]
  [TestCase("cb48cdc9c90700", true, 1000, 64, "[hello] fin=true need=true dict=false", TestName = "{m}(Raw)")]
  [TestCase("789ccb48cdc9c957c84090003a2e067d010203", false, 1000, 64, "[hello hello hello] fin=true need=false dict=false", TestName = "{m}(Trailing)")]
  [TestCase("cb48cdc9c90700010203", true, 1000, 64, "[hello] fin=true need=false dict=false", TestName = "{m}(RawTrailing)")]
  [TestCase("789ccb48cdc9c957", false, 1000, 64, "[hello][] fin=false need=true dict=false", TestName = "{m}(Truncated)")]
  [TestCase("789ccb48cdc9c957c84090003a2e", false, 1000, 64, "[hello hello hello][] fin=false need=true dict=false", TestName = "{m}(TruncatedTrailer)")]
  [TestCase("", false, 1000, 64, "[] fin=false need=true dict=false", TestName = "{m}(Empty)")]
  [TestCase("78", false, 1000, 64, "[] fin=false need=true dict=false", TestName = "{m}(HeaderOnly)")]
  [TestCase("78bb00000001", false, 1000, 64, "[] fin=false need=true dict=true", TestName = "{m}(Dictionary)")]
  [TestCase("789d01", false, 1000, 64, " DataFormatException incorrect header check / again incorrect header check", TestName = "{m}(HeaderCheck)")]
  [TestCase("7709", false, 1000, 64, " DataFormatException unknown compression method / again unknown compression method", TestName = "{m}(Method)")]
  [TestCase("8898", false, 1000, 64, " DataFormatException invalid window size / again invalid window size", TestName = "{m}(Window)")]
  [TestCase("07", true, 1000, 64, " DataFormatException invalid block type / again invalid block type", TestName = "{m}(BlockType)")]
  [TestCase("0105000000", true, 1000, 64, " DataFormatException invalid stored block lengths / again invalid stored block lengths", TestName = "{m}(StoredLengths)")]
  [TestCase("f50000", true, 1000, 64, " DataFormatException too many length or distance symbols / again too many length or distance symbols", TestName = "{m}(TooMany)")]
  [TestCase("05c081040000000010", true, 1000, 64, " DataFormatException invalid code lengths set / again invalid code lengths set", TestName = "{m}(CodeLengths)")]
  [TestCase("05c00300000000009000", true, 1000, 64, " DataFormatException invalid bit length repeat / again invalid bit length repeat", TestName = "{m}(Repeat)")]
  [TestCase("05c081000000000090ff7f", true, 1000, 64, " DataFormatException invalid bit length repeat / again invalid bit length repeat", TestName = "{m}(RepeatOver)")]
  [TestCase("05c081000000000090ff6d", true, 1000, 64, " DataFormatException invalid code -- missing end-of-block / again invalid code -- missing end-of-block", TestName = "{m}(EndOfBlock)")]
  [TestCase("0500000000000000000000000000000000000000000000000000000000000000000000000000000000000000", true, 1000, 64, " DataFormatException invalid code -- missing end-of-block / again invalid code -- missing end-of-block", TestName = "{m}(NoCodes)")]
  [TestCase("05c08100000000001000000000000000000000000000000000000000000000000000000000000000000000", true, 1000, 64, " DataFormatException invalid literal/lengths set / again invalid literal/lengths set", TestName = "{m}(Literals)")]
  [TestCase("05c2810800000000a0fda9ff01", true, 1000, 64, " DataFormatException invalid distances set / again invalid distances set", TestName = "{m}(Distances)")]
  [TestCase("1b03", true, 1000, 64, " DataFormatException invalid literal/length code / again invalid literal/length code", TestName = "{m}(LiteralCode)")]
  [TestCase("4b043e", true, 1000, 64, " DataFormatException invalid distance code / again invalid distance code", TestName = "{m}(DistanceCode)")]
  [TestCase("4b0442", true, 1000, 64, " DataFormatException invalid distance too far back / again invalid distance too far back", TestName = "{m}(TooFar)")]
  [TestCase("4b040200", true, 1000, 64, "[aaaa] fin=true need=true dict=false", TestName = "{m}(Match)")]
  [TestCase("789ccb48cdc9c957c84090003a2e0600", false, 1000, 16, "[hello hello hell] DataFormatException incorrect data check / again incorrect data check", TestName = "{m}(DataCheck16)")]
  [TestCase("789ccb48cdc9c957c84090003a2e0600", false, 1000, 17, " DataFormatException incorrect data check / again incorrect data check", TestName = "{m}(DataCheck17)")]
  public void AStream_InflatesAsTheJdkDoes(string hex, bool nowrap, int chunk, int size, string expected)
    => Assert.That(Run(Harness + $"fun f(a: Int): String = run({Bytes(hex)}, {(nowrap ? "true" : "false")}, {chunk}, {size})\n", 0), Is.EqualTo(expected));

  // 300 numbers in one dynamic block of 559 bytes, fed 7 bytes at a time into a buffer of 50.
  private const string Dynamic = "789c15d3b98103310c04c184c658fc40fe896dd33b83e24dabc44f67a78dd5d4a8a755572a4b6584a25c3e26bb4ff69d7c7539da6ecd96e64bb5872a5dd9a6d84f7e1cb395c5a85a37a5bdd45a68c2d565aaf9947bca6f153ef26c59732e153a77fe304d7fcc39e62c738639cd9c624e322764e60ad3d5c79c630e051f054e411673b86c29f828700af2e32ae62c7328300aa29893cc09e5516014040579cce11cb731e7ed4ae6847ad9ffb1dfd91fc79c65ce3087fd568a644ef039d71c0546815390cb9c610e051f054e41729deb96828f020c0683c6a030480c1283c0c031b079e7c47e04168141a01168040a8144201070040c014300804360111804068146a0104804028140c0113004003804eea30083c1a031280c1283c42030700c0c83474000040bc140d0103404054142101038040e814180c041b0100c0403414350102404710f9404082cdf75ec21e123018401a14128100a8404214070100c84674001068bc160d0183406854162101838068e81f9fb81f3217e6c182c0683416350182406814160e01818068fe019f00c168541a15128140a8544215070140c85874001080bc280d0203408054282102038080e828180c1bd5700c28230203408054282102004081eaff47d21fc0f12505814068546a1502814128540c1513014ec3d0412505814068546a1512814128540c1ef1d23010510eebd0314168541a1512814128544215070140c858780c2c1b0300c0c0d43c15030240c0183c36030d87b0a34c0b030ccda0f2e58e56a";

  [Test]
  public void ADynamicBlock_InflatesInChunks() {
    var source = Harness + $"fun f(a: Int): String {{\n  val long = (0 until 300).joinToString(\",\") {{ \"\" + (it * 7919 % 1000) }}\n"
      + $"  val text = run({Bytes(Dynamic)}, false, 7, 50)\n  return \"\" + (text.replace(\"[\", \"\").replace(\"]\", \"\") == long + \" fin=true need=true dict=false\") + \" \" + text.length\n}}\n";
    Assert.That(Run(source, 0), Is.EqualTo("true 1354"));
  }

  private const string Hello = "byteArrayOf(120, -100, -53, 72, -51, -55, -55, 87, -56, 64, -112, 0, 58, 46, 6, 125)";

  [TestCase("val i = Inflater()\n  i.setInput(" + Hello + ")\n  val b = ByteArray(10)\n  val n = i.inflate(b, 2, 5)\n  return \"$n \" + b.joinToString(\",\")", "5 0,0,104,101,108,108,111,0,0,0")]
  [TestCase("val i = Inflater()\n  i.setInput(" + Hello + ")\n  val b = ByteArray(64)\n  return \"${i.inflate(b)} ${i.inflate(b)} ${i.finished()}\"", "17 0 true")]
  [TestCase("val i = Inflater()\n  i.setInput(" + Hello + ")\n  return \"${i.inflate(ByteArray(0))} ${i.needsInput()}\"", "0 false")]
  [TestCase("val i = Inflater()\n  i.setInput(" + Hello + ")\n  i.end()\n  i.end()\n  return try { \"\" + i.inflate(ByteArray(4)) } catch (e: IllegalStateException) { \"${e.message} ${i.finished()} ${i.needsInput()}\" }", "Inflater has been closed false true")]
  [TestCase("val i = Inflater()\n  i.setInput(" + Hello + ")\n  return try { \"\" + i.inflate(ByteArray(10), 8, 5) } catch (e: IndexOutOfBoundsException) { e.message ?: \"\" }", "Range [8, 8 + 5) out of bounds for length 10")]
  [TestCase("val i = Inflater()\n  return try { i.setInput(" + Hello + ", 3, 100)\n  \"\" } catch (e: IndexOutOfBoundsException) { e.message ?: \"\" }", "Range [3, 3 + 100) out of bounds for length 16")]
  [TestCase("val i = Inflater()\n  return try { i.setInput(" + Hello + ", -1, 2)\n  \"\" } catch (e: IndexOutOfBoundsException) { e.message ?: \"\" }", "Range [-1, -1 + 2) out of bounds for length 16")]
  [TestCase("val i = Inflater()\n  i.setInput(" + Hello + ", 0, 0)\n  return \"${i.inflate(ByteArray(4))} ${i.needsInput()} ${i.finished()}\"", "0 true false")]
  public void TheMembers_AreTheJdks(string body, string expected)
    => Assert.That(Run("import java.util.zip.Inflater\n\nfun f(a: Int): String {\n  " + body + "\n}\n", 0), Is.EqualTo(expected));

  // MediaDroyd's TiffCompression.inflate, its ByteArrayOutputStream replaced by an array.
  private const string Strip = "import java.util.zip.DataFormatException\nimport java.util.zip.Inflater\n\n"
    + "fun inflate(data: ByteArray, expected: Int): ByteArray {\n  val inflater = Inflater()\n  inflater.setInput(data)\n  val out = ByteArray(expected)\n  var size = 0\n  val buffer = ByteArray(4)\n"
    + "  try {\n    while (!inflater.finished() && size < expected) {\n      val n = inflater.inflate(buffer)\n      if (n == 0 && (inflater.needsInput() || inflater.needsDictionary())) break\n"
    + "      for (k in 0 until n) if (size + k < expected) out[size + k] = buffer[k]\n      size += n\n    }\n  } finally {\n    inflater.end()\n  }\n  return out.copyOf(if (size < expected) size else expected)\n}\n\n"
    + "fun f(a: Int): String = try { inflate(" + Hello + ", a).joinToString(\"\") { \"\" + it.toInt().toChar() } } catch (e: DataFormatException) { \"bad \" + e.message }\n";

  [TestCase(100, "hello hello hello")]
  [TestCase(5, "hello")]
  [TestCase(0, "")]
  public void MediaDroydsLoop_InflatesAStrip(int expected, string text)
    => Assert.That(Run(Strip, expected), Is.EqualTo(text));

  [TestCase(100, "hello hello hello")]
  [TestCase(5, "hello")]
  public void MediaDroydsLoop_RunsInCSharp(int expected, string text) {
    var module = Import(Strip);
    var code = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.Multiple(() => {
      Assert.That(GeneratedCSharp.Compile(code, false).Method("f").Invoke(null, [expected]), Is.EqualTo(text), code);
      Assert.That(code, Does.Contain("JdkRuntime_java_util_zip_Inflater"));
    });
  }

  [Test]
  public void TheRuntime_HasItsOwnNamesAndStaysOutOfOtherPrograms() {
    var used = Import(Strip).Types.Select(type => type.Name).ToList();
    var plain = Import("fun f(a: Int): String = \"\" + a").Types.Select(type => type.Name).ToList();
    Assert.Multiple(() => {
      Assert.That(used, Has.Some.StartsWith("JdkRuntime_java_util_zip_Inflater"));
      Assert.That(used, Has.Some.StartsWith("JdkRuntime_java_util_zip_DataFormatException"));
      Assert.That(plain, Has.None.StartsWith("JdkRuntime_"));
    });
  }

  [TestCase("import java.util.zip.*\nfun f(a: Int): String = try { \"\" + Inflater().inflate(ByteArray(a)) } catch (e: DataFormatException) { \"\" }", 3, "0")]
  [TestCase("import java.util.*\nimport java.util.zip.Inflater\nobject Tools {\n  fun g(): Int = 1\n}\nclass Box\nfun f(a: Int): String = \"\" + Inflater().needsInput() + Tools.g() + a", 2, "true12")]
  [TestCase("fun f(a: Int): Int = intArrayOf(7, 8).firstOrNull() ?: a", 0, "7")]
  [TestCase("fun f(a: Int): Int = IntArray(a).firstOrNull() ?: -1", 0, "-1")]
  [TestCase("fun f(a: Int): Int = IntArray(a) { it + 4 }.lastOrNull() ?: -1", 3, "6")]
  [TestCase("fun f(a: Int): Int = IntArray(a).lastOrNull() ?: -1", 0, "-1")]
  [TestCase("fun f(a: Int): Int = intArrayOf(7, 8, a).firstOrNull { it > 7 } ?: -1", 9, "8")]
  public void TheStarImportAndTheEndsOfAnArray_AreKotlins(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("import java.util.zip.Inflater\nfun f(a: Int): String { Inflater().reset()\n  return \"\" }", "PLY1630", "reset")]
  [TestCase("import java.util.zip.Inflater\nfun f(a: Int): String { Inflater().setDictionary(ByteArray(a))\n  return \"\" }", "PLY1630", "setDictionary")]
  [TestCase("import java.util.zip.Inflater\nclass Inflater\nfun f(a: Int): String = \"\"", "PLY1640", "java.util.zip.Inflater")]
  [TestCase("import java.util.zip.Inflater\nobject DataFormatException\nfun f(a: Int): String = \"\"", "PLY1640", "java.util.zip.DataFormatException")]
  [TestCase("fun f(a: Int): Int = Inflater().inflate(ByteArray(a))", "PLY1630", "Inflater")]
  public void OutsideTheSubset_IsRefused(string source, string code, string named) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
      Assert.That(string.Join(Environment.NewLine, result.Diagnostics), Does.Contain(named));
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.File), Has.All.EqualTo("Snippet.kt"));
    });
  }

}
