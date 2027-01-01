using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Kotlin's <c>Array&lt;T&gt;</c> in the frontend (#2568): <c>arrayOf</c>, <c>emptyArray</c>,
/// <c>arrayOfNulls</c> and <c>Array(n) { … }</c> of arrays, objects, enums and strings, what a snippet
/// computes in the interpreter, the C# and the JavaScript written for them, and what is refused. The
/// fixture <c>Arrays.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinArraysTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // Arrays of arrays, of objects, of enums, of strings and of nullable references; the element type
  // from the elements, the type arguments, the expected type and the initializer; nested Array(n).
  [TestCase("fun f(a: Int): Int {\n  val m = Array(3) { i -> IntArray(3) { j -> i * j + a } }\n  return m[2][2] + m.size\n}", 1, "8")]
  [TestCase("val DIRS = arrayOf(intArrayOf(1, 2), intArrayOf(3, 4, 5))\nfun f(a: Int): Int = DIRS[1][a] + DIRS.size", 2, "7")]
  [TestCase("class P(val x: Int)\nfun f(a: Int): Int {\n  val ps = Array(a) { P(it * 10) }\n  var s = 0\n  for (p in ps) s += p.x\n  return s + arrayOf(P(1), P(2))[1].x + ps.size\n}", 3, "35")]
  [TestCase("enum class Kind { A, B, C }\nfun f(a: Int): Int {\n  val h = Array(a) { Kind.B }\n  h[0] = Kind.C\n  var s = 0\n  for (k in h) s += k.ordinal\n  return s\n}", 4, "5")]
  [TestCase("fun f(a: Int): String {\n  val names = Array(a) { \"n$it\" }\n  return names[0] + names[a - 1] + emptyArray<String>().size + arrayOf(\"x\", \"y\")[1]\n}", 3, "n0n20y")]
  [TestCase("fun f(a: Int): Float {\n  val e = Array(2) { i -> Array(2) { j -> FloatArray(2) { k -> (i + j + k + a).toFloat() } } }\n  return e[1][1][1]\n}", 2, "5")]
  [TestCase("fun f(a: Int): Int {\n  val r = arrayOfNulls<IntArray>(2)\n  r[1] = intArrayOf(5, a)\n  return (r[0]?.size ?: 9) + r[1]!![1]\n}", 3, "12")]
  [TestCase("class P(val x: Int)\nfun f(a: Int): Int {\n  val t: Array<IntArray> = arrayOf()\n  val u: Array<P?> = arrayOfNulls(a)\n  u[0] = P(4)\n  return t.size + u.size + (u[0]?.x ?: 0) + u.lastIndex\n}", 3, "9")]
  [TestCase("fun f(a: Int): Int {\n  val m = arrayOf<IntArray>(intArrayOf(a))\n  val n: Array<IntArray> = Array(a) { m[0] }\n  n[0][0] = 7\n  return m[0][0] + n.size\n}", 2, "9")]
  [TestCase("fun total(rows: Array<IntArray>): Int {\n  var s = 0\n  for (i in rows.indices) for (v in rows[i]) s += v\n  return s\n}\nfun f(a: Int): Int = total(Array(a) { IntArray(it + 1) { 1 } })", 3, "6")]
  [TestCase("fun f(a: Int): Int = Array(0) { IntArray(a) }.size + Array(1) { it }.size", 3, "1")]
  [TestCase("fun f(a: Int): Int {\n  val buckets = Array(a) { mutableListOf<Int>() }\n  for (i in 0 until 10) buckets[i % a].add(i)\n  return buckets[0].size * 10 + buckets[a - 1].size\n}", 3, "43")]
  public void Arrays_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // An element of a new array of nullable references is null until stored.
  [Test]
  public void ANewArrayOfNullableReferences_HoldsNulls()
    => Assert.That(Run("class P(val x: Int)\nfun f(a: Int): Int {\n  val u = arrayOfNulls<P>(a)\n  var n = 0\n  for (p in u) if (p == null) n++\n  return n\n}", 4), Is.EqualTo("4"));

  // C# sizes an array of arrays in its first rank; JavaScript holds references in an Array, not in a
  // typed array, and fills a new array of nullable references with null.
  [Test]
  public void ArraysOfReferences_AreWrittenForCSharpAndJavaScript() {
    var module = Import("class P(val x: Int)\nfun f(a: Int): Int {\n  val r = arrayOfNulls<IntArray>(a)\n  val m = Array(a) { IntArray(2) }\n  val ps = arrayOf(P(1))\n  return m.size + r.size + ps[0].x\n}");
    var csharp = CSharpEmitter.Emit(module, CSharpProfile.Default).Single().Content;
    var javascript = JavaScriptEmitter.Emit(module, JavaScriptProfile.Default).Single().Content;
    Assert.Multiple(() => {
      Assert.That(csharp, Does.Contain("new int[a][]").And.Contain("new P[] {"));
      Assert.That(javascript, Does.Contain("$new($len(a), null)").And.Contain("[new P(1)]").And.Not.Contain("Float64Array"));
    });
  }

  [TestCase("val a: Array<Int?> = arrayOfNulls(2)", "PLY1640")]
  [TestCase("val a = arrayOfNulls<Int>(2)", "PLY1640")]
  [TestCase("val a = emptyArray()", "PLY1640")]
  [TestCase("val a = arrayOf()", "PLY1640")]
  [TestCase("val a = arrayOfNulls(2)", "PLY1640")]
  [TestCase("fun f(a: Int): Int = Array(a) { i, j -> i }.size", "PLY1630")]
  [TestCase("fun f(a: Int): Int = Array(a) { val x = 1 }.size", "PLY1630")]
  [TestCase("fun f(a: Int): Int = Array(a).size", "PLY1630")]
  [TestCase("fun f(a: Int): Int = emptyArray<Int>(a).size", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
