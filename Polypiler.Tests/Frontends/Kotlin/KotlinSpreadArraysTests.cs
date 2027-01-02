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

  private const string Names = "fun names(vararg xs: String): String = xs.joinToString(\"/\") + \":\" + xs.size\n";
  private const string Concat = "fun concat(vararg ps: ByteArray): String = ps.fold(ByteArray(0)) { a, b -> a + b }.joinToString()\n";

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

  [TestCase(Names + "fun ch(a: Array<String>): String { a[0] = \"z\"\n  return \"q\" }\nfun f(): String { val a = arrayOf(\"b\", \"c\")\n  return names(*a, ch(a)) + \" \" + a[0] }", "b/c/q:3 z", TestName = "{m}(a later value writes the array)")]
  [TestCase(Names + "fun ch(a: Array<String>): String { a[0] = \"z\"\n  return \"q\" }\nfun f(): String { val a = arrayOf(\"b\", \"c\")\n  return names(ch(a), *a) }", "q/z/c:3", TestName = "{m}(an earlier value writes the array)")]
  [TestCase(Names + "fun ch(a: Array<String>): Array<String> { a[0] = a[0] + \"z\"\n  return a }\nfun f(): String { val a = arrayOf(\"b\", \"c\")\n  return names(*a, *ch(a), *a) }", "b/c/bz/c/bz/c:6", TestName = "{m}(a later spread writes the array)")]
  [TestCase(Concat + "fun ch(a: Array<ByteArray>): ByteArray { a[0] = byteArrayOf(9)\n  return byteArrayOf(7) }\nfun f(): String { val a = arrayOf(byteArrayOf(1), byteArrayOf(2))\n  return concat(*a, ch(a)) }", "1, 2, 7", TestName = "{m}(a later value replaces an inner array)")]
  [TestCase("fun s(vararg xs: Int): String = xs.joinToString()\nfun ch(a: IntArray): Int { a[0] = 9\n  return 7 }\nfun f(): String { val a = intArrayOf(1, 2)\n  return s(*a, ch(a)) }", "9, 2, 7", TestName = "{m}(numbers are read after every part)")]
  [TestCase(Names + "var n = 0\nfun bump(): Int { n++\n  return n }\nfun f(): String { val a = arrayOf(\"x\")\n  return bump().toString() + names(*a, bump().toString()) + n }", "1x/2:22", TestName = "{m}(an operand before the call)")]
  [TestCase(Names + "fun t(): String { throw IllegalStateException(\"no\") }\nfun f(): String { val a = arrayOf(\"a\")\n  val b = false\n  return \"${b && names(*a, t()) == \"\"} ${if (b) names(*a, t()) else \"else\"}\" }", "false else", TestName = "{m}(a call that is not reached)")]
  [TestCase(Names + "fun f(): String { val s = mutableSetOf(\"b\", \"a\", \"b\")\n  val a = s.toTypedArray()\n  s.add(\"c\")\n  a[0] = \"z\"\n  return \"$s ${names(*a)}\" }", "[b, a, c] z/a:2", TestName = "{m}(a set and its array)")]
  [TestCase("fun f(): String { val s = HashSet<Int>()\n  s.add(40)\n  s.add(33)\n  s.add(2)\n  return s.toTypedArray().joinToString() }", "33, 2, 40", TestName = "{m}(a HashSet in its order)")]
  [TestCase("fun f(): String { val l = mutableListOf(1, 2, 3)\n  val a = l.toTypedArray()\n  a[0] = 9\n  l[1] = 8\n  l.add(4)\n  return \"$l ${a.joinToString()}\" }", "[1, 8, 3, 4] 9, 2, 3", TestName = "{m}(a list of numbers and its array)")]
  [TestCase("data class P(var x: Int)\nfun f(): String { val l = listOf(P(1), P(2))\n  val a = l.toTypedArray()\n  a[0].x = 7\n  return \"$l ${a.size}\" }", "[P(x=7), P(x=2)] 2", TestName = "{m}(a list of objects shares them)")]
  public void AVarargAndAnArrayOfAList_AreAsInKotlin(string source, string expected) {
    var module = Import(source);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.Multiple(() => {
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [])), Is.EqualTo(expected));
      Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(expected), text);
    });
  }

  [Test]
  public void ASpreadOfAnotherType_IsRefusedByName()
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", Names + "fun f(): String = names(\"a\", *intArrayOf(1))").Diagnostics.Select(diagnostic => diagnostic.Message)), Does.Contain("a spread of an IntArray into a vararg of Array<String>"));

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
