using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Function types, lambdas and the inline functions of the standard library in the Kotlin frontend
/// (#2365): what a snippet computes in the interpreter, and the uses outside the subset refused with
/// the code of their family. The fixture <c>Lambdas.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinLambdasTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  [TestCase("fun f(a: Int): Int { val g: (Int) -> Int = { it * 2 }; return g(a) }", 3, "6")]
  [TestCase("fun f(a: Int): Int { val g: (Int, Int) -> Int = { x, y -> x - y }; return g(a, 1) + g.invoke(10, a) }", 3, "9")]
  [TestCase("fun f(a: Int): Int { val g = { x: Int -> x + 1 }; return g(a) }", 3, "4")]
  [TestCase("fun f(a: Int): Int { var n = 0; val add: (Int) -> Unit = { n += it }; add(a); add(a); return n }", 3, "6")]
  [TestCase("fun twice(x: Int, g: (Int) -> Int): Int = g(g(x))\nfun f(a: Int): Int = twice(a) { it + 5 }", 1, "11")]
  [TestCase("fun apply(g: () -> Int): Int = g()\nfun f(a: Int): Int = apply { if (a > 0) a else -a }", -4, "4")]
  [TestCase("fun f(a: Int): Int { val g: (Int) -> Int = lbl@{ if (it > 2) return@lbl 100; it }; return g(a) + g(1) }", 3, "101")]
  [TestCase("fun f(a: Int): Int { val g: ((Int) -> Int)? = if (a > 0) ({ x -> x }) else null; return g?.invoke(a) ?: -1 }", 0, "-1")]
  [TestCase("fun f(a: Int): Int { val g: ((Int) -> Int)? = if (a > 0) ({ x -> x * 2 }) else null; return g?.invoke(a) ?: -1 }", 4, "8")]
  [TestCase("fun f(a: Int): Int { var s = 0; listOf(1, 2, a).forEach { s += it }; return s }", 3, "6")]
  [TestCase("fun f(a: Int): Int { var s = 0; listOf(1, 2, a).forEachIndexed { i, v -> s += i * v }; return s }", 3, "8")]
  [TestCase("fun f(a: Int): String = listOf(1, 2, a).map { it * 10 }.toString()", 3, "[10, 20, 30]")]
  [TestCase("fun f(a: Int): String = listOf(1, 2, a).mapIndexed { i, v -> i + v }.toString()", 3, "[1, 3, 5]")]
  [TestCase("fun f(a: Int): String = listOf(1, 2, a).filter { it % 2 == 1 }.toString()", 3, "[1, 3]")]
  [TestCase("fun f(a: Int): String = listOf(1, 2, a).filterNot { it % 2 == 1 }.toString()", 3, "[2]")]
  // filter and filterNot of a String are a String of the characters kept (#3155), as kotlinc printed them.
  [TestCase("fun f(a: Int): String = \"abcb\".filterNot { it == 'b' }", 0, "ac")]
  [TestCase("fun f(a: Int): String = \"abc\".filter { it > 'a' + a } + \"|\" + \"abc\".filterNot { it > 'a' + a }", 1, "c|ab")]
  [TestCase("fun f(a: Int): String = \"\".filter { it == 'x' } + \"|\" + \"xyz\".filter { a == 0 } + \"|\" + \"xyz\".filterNot { a == 0 } + \"|\" + \"xyz\".filter { a == 0 }.length", 0, "|xyz||3")]
  [TestCase("fun f(a: Int): Boolean = listOf(1, 2, a).any { it > 2 }", 3, "true")]
  [TestCase("fun f(a: Int): Boolean = listOf(1, 2, a).all { it > 2 }", 3, "false")]
  [TestCase("fun f(a: Int): Boolean = listOf(1, 2, a).none { it > 5 }", 3, "true")]
  [TestCase("fun f(a: Int): Int = listOf(1, 2, a).count { it >= 2 }", 3, "2")]
  [TestCase("fun f(a: Int): Int = listOf(1, 2, a).sumOf { it * it }", 3, "14")]
  [TestCase("fun f(a: Int): Long = listOf(1, 2, a).sumOf { it.toLong() }", 3, "6")]
  [TestCase("fun f(a: Int): Double = listOf(1, 2, a).sumOf { it * 0.5 }", 3, "3")]
  [TestCase("fun f(a: Int): Int = listOf(1, 2, a).firstOrNull { it > 1 } ?: -1", 3, "2")]
  [TestCase("fun f(a: Int): Int = listOf(1, 2, a).lastOrNull { it > 1 } ?: -1", 3, "3")]
  [TestCase("fun f(a: Int): Int = listOf(1, 2, a).first { it > 5 }", 3, "trap: key not found")]
  [TestCase("fun f(a: Int): Int = listOf(1, 2, a).indexOfFirst { it > 1 }", 3, "1")]
  [TestCase("fun f(a: Int): Int = listOf(1, 2, a).indexOfLast { it > 5 }", 3, "-1")]
  [TestCase("fun f(a: Int): Int = listOf(4, 2, a).maxOf { it * 2 }", 3, "8")]
  [TestCase("fun f(a: Int): Int = listOf(4, 2, a).minOf { it * 2 }", 3, "4")]
  [TestCase("fun f(a: Int): Int = emptyList<Int>().maxOf { it * a }", 3, "trap: key not found")]
  [TestCase("fun f(a: Int): String = listOf(\"aa\", \"b\", \"cccc\").maxByOrNull { it.length } ?: \"\"", 3, "cccc")]
  [TestCase("fun f(a: Int): Int = listOf(1, 2, a).fold(10) { acc, v -> acc - v }", 3, "4")]
  [TestCase("fun f(a: Int): String = listOf(1, 2, a).joinToString(\"-\") { \"<$it>\" }", 3, "<1>-<2>-<3>")]
  [TestCase("fun f(a: Int): Int { var s = 0; (0 until a).forEach { s += it }; return s }", 4, "6")]
  [TestCase("fun f(a: Int): Int { var s = 0; for (i in 0 until 5) { listOf(1, 2).forEach { if (it == 2) return s; s += i } }; return -1 }", 0, "0")]
  [TestCase("fun f(a: Int): Int { var s = 0; listOf(1, 2, a).forEach { if (it == 2) return@forEach; s += it }; return s }", 3, "4")]
  [TestCase("fun f(a: Int): String = listOf(1, 2, a).map { if (it == 2) return@map 0; it }.toString()", 3, "[1, 0, 3]")]
  [TestCase("fun f(a: Int): Int = a.let { it * 3 }", 2, "6")]
  [TestCase("fun f(a: Int): Int { var n = 0; val b = a.also { n = it + 1 }; return b + n }", 2, "5")]
  [TestCase("fun f(a: Int): Int = a.takeIf { it > 2 } ?: -1", 2, "-1")]
  [TestCase("fun f(a: Int): Int = a.takeUnless { it > 2 } ?: -1", 2, "2")]
  [TestCase("fun f(a: Int): Int { val s: String? = if (a > 0) \"abc\" else null; return s?.let { it.length } ?: -1 }", 1, "3")]
  [TestCase("fun f(a: Int): Int { val s: String? = if (a > 0) \"abc\" else null; return s?.let { it.length } ?: -1 }", 0, "-1")]
  [TestCase("fun f(a: Int): Int { var s = 0; for (i in 0 until 4) { listOf(1, 2).forEach { if (i == a) break; s += it } }; return s }", 2, "6")]
  [TestCase("fun f(a: Int): Int { var s = 0; intArrayOf(5, 6, a).indices.forEach { s += it }; return s }", 7, "3")]
  [TestCase("fun f(a: Int): Int = (a downTo 1).count { it % 2 == 0 }", 7, "3")]
  [TestCase("fun f(a: Int): Int = \"kotlin\".count { it == 'o' || it.code == a }", 110, "2")]
  [TestCase("fun f(a: Int): Int { val g: (Int) -> Int = g@{ if (it > 0) it * 2 else return@g -it }; return g(a) }", -3, "3")]
  [TestCase("fun f(a: Int): Int { val g: (Int) -> Int = g@{ return@g it + 1 }; return g(a) }", 3, "4")]
  [TestCase("fun f(a: Int): Int = if (a > 0) a else return 7", -1, "7")]
  [TestCase("fun f(a: Int): Int { val g: () -> Unit = { }; g(); return a }", 4, "4")]
  [TestCase("fun f(a: Int): String = listOf(1, 2, a).map { if (it > 1) \"a\" else \"b\" }.toString()", 0, "[b, a, b]")]
  [TestCase("fun f(a: Int): Int { var n = 0; a.let { n = it * 2 }; return n }", 4, "8")]
  [TestCase("fun f(a: Int): Int { listOf(1).forEach { return@f 5 }; return a }", 4, "5")]
  [TestCase("fun f(a: Int): Int { val g: (Int) -> Int = { x: Int -> x + a }; return g(1) }", 4, "5")]
  [TestCase("fun f(a: Int): String = listOf(1, 2, a).mapNotNull { if (it > 1) it else null }.toString()", 3, "[2, 3]")]
  [TestCase("fun f(a: Int): String = listOf(1, 2, a).mapNotNull { it * 2 }.toString()", 3, "[2, 4, 6]")]
  [TestCase("fun f(a: Int): String = listOf(5, 6, a).filterIndexed { i, v -> i != 1 && v > 0 }.toString()", 7, "[5, 7]")]
  [TestCase("fun f(a: Int): Int = listOf(1, 2, a).last { it < 3 }", 3, "2")]
  [TestCase("fun f(a: Int): Int = listOf(1, 2, a).last { it > 5 }", 3, "trap: key not found")]
  [TestCase("fun f(a: Int): String = (if (a > 0) listOf(\"ab\") else emptyList()).maxByOrNull { it.length } ?: \"none\"", 0, "none")]
  [TestCase("fun f(a: Int): Long = listOf(3L, a.toLong()).minOf { it }", 1, "1")]
  [TestCase("fun f(a: Int): String = listOf(1, a).joinToString { \"$it\" }", 2, "1, 2")]
  [TestCase("fun f(a: Int): Int { val s: String? = if (a > 0) \"ab\" else null; var n = 0; s?.also { n = it.length }; return n }", 1, "2")]
  [TestCase("fun f(a: Int): Int { val s: String? = if (a > 0) \"ab\" else null; var n = 0; s?.also { n = it.length }; return n }", 0, "0")]
  [TestCase("fun f(a: Int): Boolean = a < 0 || listOf(1, 2).any { it == a }", 2, "true")]
  [TestCase("fun f(a: Int): Boolean = a < 0 || listOf(1, 2).any { it == a }", 3, "false")]
  [TestCase("fun f(a: Int): Boolean = a > 0 && listOf(1, 2).all { it < a }", 0, "false")]
  [TestCase("fun g(a: Int): (Int) -> Int = { it + a }\nfun f(a: Int): Int = g(a)(10)", 4, "14")]
  [TestCase("class C(val h: (Int) -> Int) {\n  fun run(x: Int): Int = h(x)\n}\nfun f(a: Int): Int = C { it * 3 }.run(a)", 4, "12")]
  [TestCase("fun f(a: Int): Int = setOf(1, 2, a).sumOf { it }", 2, "3")]
  [TestCase("fun f(a: Int): Int = intArrayOf(4, a).indexOfFirst { it == a }", 9, "1")]
  [TestCase("fun f(a: Int): Int = listOf(\"x\", \"yy\").minByOrNull { it.length * a }?.length ?: 0", -1, "2")]
  [TestCase("fun f(a: Int): Int { var n = 0; val g: (Int) -> Unit = { n = it; listOf(it).size }; g(a); return n }", 4, "4")]
  public void Lambdas_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));


  [TestCase("fun f(): Int { val g = { x -> x }; return 1 }", "PLY1630")]
  [TestCase("fun f(): Int { val g: (Int) -> Int = { a, b -> a }; return 1 }", "PLY1630")]
  [TestCase("fun f(): Int { val g: (Int) -> Int = { a: Long -> 1 }; return 1 }", "PLY1630")]
  [TestCase("fun f(): Int { val g: (Int) -> Int = { if (it > 0) return 1; it }; return g(1) }", "PLY1630")]
  [TestCase("fun f(): Int { val g: (Int) -> Int = { return@nope 1 }; return 1 }", "PLY1630")]
  [TestCase("fun f(): Int { val g: (Int) -> Int = { it }; return g(1, 2) }", "PLY1630")]
  [TestCase("fun f(): Int { val g: (Int) -> Int = { it }; return g(x = 1) }", "PLY1630")]
  [TestCase("fun f(): Int { val g: (() -> Int)? = null; return g() }", "PLY1630")]
  [TestCase("fun f(g: (Unit) -> Int): Int = 1", "PLY1640")]
  [TestCase("fun f(g: suspend Int.() -> Int): Int = 1", "PLY1600")]
  [TestCase("fun f(): Int { val g: (Int) -> Int = { }; return 1 }", "PLY1630")]
  [TestCase("fun f(): Int { val g: (Int) -> Int = { if (it > 0) 1 else return@g 2 }; return 1 }", "PLY1630")]
  [TestCase("fun f(): Int { val g: (Int) -> Int = g@{ if (it > 0) 1 else return@g 2 }; return g(1) }", "")]
  [TestCase("fun f(): Int { val g = lbl@{ x: Int -> val h: (Int) -> Int = { return@lbl 2 }; x }; return 1 }", "PLY1630")]
  [TestCase("fun f(): Int = listOf(1).sumOf { it.toByte() }.toInt()", "PLY1630")]
  [TestCase("fun f(): Int = listOf(1.0).maxOf { listOf(it) }.size", "PLY1630")]
  [TestCase("fun f(): Int = listOf(true).maxOf { it }", "PLY1630")]
  [TestCase("fun f(): String = listOf(\"a\").joinToString(\"-\", \"p\") { it }", "PLY1630")]
  [TestCase("fun f(): Int = listOf(1).fold { a, b -> a }", "PLY1630")]
  [TestCase("fun f(): Int = 1.run { 2 }", "")]
  [TestCase("fun f(): Int = 1.apply { }", "")]
  [TestCase("fun f(): Int = 1.run { x -> 2 }", "PLY1630")]
  [TestCase("fun f(): Int = listOf(1).map { a, b -> a }.size", "PLY1630")]
  [TestCase("typealias W = UShort\nfun f(): String = \"ab\".map { it }.toString()", "PLY1640")]
  [TestCase("fun f(): Int = mapOf(1 to 2).count { true }", "PLY1630")]
  [TestCase("fun f(): Int = mapOf(1 to 2)?.count { true } ?: 0", "PLY1630")]
  [TestCase("fun f(): Int = \"ab\".filter { 1 }.length", "PLY1601")]
  [TestCase("fun f(): String = \"ab\".filterNot { \"x\" }", "PLY1601")]
  [TestCase("fun f(): Int { val c: CharSequence = \"abc\"; return c.filter { it != 'b' }.length }", "PLY1640")]
  [TestCase("fun f(): Int = listOf(1).windowed { true }", "PLY1620")]
  [TestCase("fun f(): Int { val g: (Int) -> Int = { it }; return g.invoke(1).let { return@let it } }", "")]
  [TestCase("fun f(): Int = listOf(1).first { return@first true }", "")]
  [TestCase("fun f(): Int = listOf(1).map { return@map }.size", "PLY1640")]
  [TestCase("fun f(): Int = listOf(1).forEach { return@forEach 1 }.let { 2 }", "")]
  [TestCase("fun f(): Int = 5.takeIf { it > 3 }!!", "")]
  [TestCase("fun f(): Int = intArrayOf(1).count { it > 0 } + (1..2).sumOf { it }", "")]
  [TestCase("fun f(): Int = listOf(listOf(1)).firstOrNull { it.size > 0 }?.size ?: 0", "")]
  [TestCase("fun f(): Int = listOf(1L).maxByOrNull { it }?.toInt() ?: 0", "")]
  [TestCase("fun f(): Int = listOf(1).let { it.size }", "")]
  [TestCase("fun f(): Int = 1.also { }.let { }.hashCode()", "PLY1601")]
  [TestCase("fun f() { val x: String? = null; x?.let { println(it) } }", "")]
  [TestCase("fun f(): Int { var n = 0; for (i in 0 until 3) { listOf(1).forEach { if (i == 1) continue; n += it } }; return n }", "")]
  [TestCase("fun f(): Int { listOf(1).forEach { break }; return 1 }", "PLY1610")]
  [TestCase("fun f(): Int = listOf(1).filter { return@filter }.size", "PLY1630")]
  [TestCase("fun f(a: Int): Int = (a)(1)", "PLY1630")]
  [TestCase("fun f(): Int { val g: (Int, Int) -> Int = { 1 }; return 1 }", "PLY1630")]
  public void UseOutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    if (code.Length == 0) {
      Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
      return;
    }

    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }

}
