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
/// <c>toTypedArray()</c> of a list or a set and a spread into a <c>vararg</c> of strings or of primitive
/// arrays (#4373), gathered through a list the IR copies into the array. The expected values are those
/// kotlinc 2.4.21 prints.
/// </summary>
[TestFixture]
public sealed class KotlinSpreadArraysTests {

  private const string Joined = "fun concat(vararg parts: ByteArray): ByteArray = parts.fold(ByteArray(0)) { acc, p -> acc + p }\n"
    + "fun names(vararg xs: String): String = xs.joinToString(\"/\") + \":\" + xs.size\n"
    + "fun f(a: Int): String {\n  val parts = mutableListOf(byteArrayOf(1, 2))\n  if (a > 0) parts += byteArrayOf(3)\n"
    + "  parts += ByteArray(a) { (it * 10).toByte() }\n  val joined = concat(*parts.toTypedArray())\n"
    + "  val mixed = concat(byteArrayOf(9), *parts.toTypedArray(), byteArrayOf(8))\n"
    + "  val none = concat(*mutableListOf<ByteArray>().toTypedArray())\n  val words = if (a > 0) listOf(\"b\", \"c\") else listOf<String>()\n"
    + "  val typed = words.toTypedArray()\n  if (typed.size == 2) {\n    val t = typed[0]\n    typed[0] = typed[1]\n    typed[1] = t\n  }\n"
    + "  return \"${joined.joinToString()} | ${mixed.joinToString()} | ${none.size} | ${names(\"a\", *typed, \"d\")} | ${names(*typed)} | ${words}\"\n}\n";

  private const string Two = "1, 2, 3, 0, 10 | 9, 1, 2, 3, 0, 10, 8 | 0 | a/c/b/d:4 | c/b:2 | [b, c]";
  private const string Zero = "1, 2 | 9, 1, 2, 8 | 0 | a/d:2 | :0 | []";

  // Spreads of a vararg's own array of strings, and of an Array<IntArray>, once and twice.
  private const string Forwarded = "fun g(vararg ps: String): Int = ps.size\nfun h(vararg ps: String): Int = g(*ps, \"z\") * 10 + g(*ps)\n"
    + "fun k(vararg xs: IntArray): Int = xs.sumOf { it.size }\nfun m(a: Array<IntArray>): Int = k(*a) * 100 + k(*a, *a)\n"
    + "fun f(a: Int): String = \"${h(\"x\", \"y\")} ${h()} ${m(arrayOf(IntArray(a), IntArray(2 * a)))} ${m(arrayOf())}\"\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [TestCase(2, Two)]
  [TestCase(0, Zero)]
  public void ASpreadOfAListsArray_GathersItsElements(int a, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Joined), new PrototypeCall("f", [a])), Is.EqualTo(expected));

  [Test]
  public void ASpreadOfAnArray_IsCopiedIntoTheVararg()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Forwarded), new PrototypeCall("f", [1])), Is.EqualTo("32 10 306 0"));

  [Test]
  public void TheSpreads_RunInCSharp() {
    var text = LegalizedCSharp.Emit(Import(Joined), CSharpProfile.Default)[0].Content;
    var compiled = GeneratedCSharp.Compile(text, false);
    var forwarded = LegalizedCSharp.Emit(Import(Forwarded), CSharpProfile.Default)[0].Content;
    Assert.Multiple(() => {
      Assert.That(compiled.Method("f").Invoke(null, [2]), Is.EqualTo(Two), text);
      Assert.That(compiled.Method("f").Invoke(null, [0]), Is.EqualTo(Zero), text);
      Assert.That(GeneratedCSharp.Compile(forwarded, false).Method("f").Invoke(null, [1]), Is.EqualTo("32 10 306 0"), forwarded);
    });
  }

  [TestCase("fun f(): Int = mapOf(1 to 2).toTypedArray().size")]
  [TestCase("fun f(): Int = listOf(1).toTypedArray(1).size")]
  public void OtherForms_AreRefused(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member("PLY1620"), string.Join("\n", result.Diagnostics));
    });
  }
}
