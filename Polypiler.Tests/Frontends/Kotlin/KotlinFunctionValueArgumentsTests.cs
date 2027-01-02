using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// What stands for the lambda of a function of the library (#4868): a function value, <c>filterIsInstance</c> as the cast that
/// keeps an element; and <c>firstOrNull()</c> and <c>lastOrNull()</c> of an array. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinFunctionValueArgumentsTests {

  /// <summary>The snippets, each with the arguments of <c>f</c> and what <c>kotlinc</c>'s code gives for them.</summary>
  private static readonly (string Source, (int Argument, string Expected)[] Calls)[] _snippets = [
    ("sealed interface Item0 { val n: String }\ndata class Mov0(override val n: String, val k: Int) : Item0\ndata class Sho0(override val n: String) : Item0\nfun all0(a: Int): List<Item0> = List(a) { if (it % 2 == 0) Mov0(\"m$it\", it) else Sho0(\"s$it\") }\nfun f(a: Int): String = \"\" + all0(a).filterIsInstance<Mov0>()", [(0, "[]"), (1, "[Mov0(n=m0, k=0)]"), (2, "[Mov0(n=m0, k=0)]"), (5, "[Mov0(n=m0, k=0), Mov0(n=m2, k=2), Mov0(n=m4, k=4)]")]),
    ("sealed interface Item1 { val n: String }\ndata class Mov1(override val n: String, val k: Int) : Item1\ndata class Sho1(override val n: String) : Item1\nfun all1(a: Int): List<Item1> = List(a) { if (it % 2 == 0) Mov1(\"m$it\", it) else Sho1(\"s$it\") }\nfun f(a: Int): String = \"${all1(a).filterIsInstance<Mov1>().sumOf { it.k }} ${all1(a).filterIsInstance<Sho1>().size} ${all1(a).filterIsInstance<Item1>().size}\"", [(0, "0 0 0"), (5, "6 2 5")]),
    ("sealed interface Item2 { val n: String }\ndata class Mov2(override val n: String, val k: Int) : Item2\ndata class Sho2(override val n: String) : Item2\nfun all2(a: Int): List<Item2> = List(a) { if (it % 2 == 0) Mov2(\"m$it\", it) else Sho2(\"s$it\") }\nfun f(a: Int): String = all2(a).filterIsInstance<Mov2>().filter { it.k > 0 }.sortedByDescending { it.k }.joinToString { it.n }", [(0, ""), (3, "m2"), (7, "m6, m4, m2")]),
    ("sealed interface Item3 { val n: String }\ndata class Mov3(override val n: String, val k: Int) : Item3\ndata class Sho3(override val n: String) : Item3\nfun f(a: Int): String { val xs: Array<Item3?> = arrayOf(null, Mov3(\"x\", a), null, Sho3(\"y\")); return \"\" + xs.filterIsInstance<Mov3>() + xs.filterIsInstance<Item3>().map { it.n } }", [(3, "[Mov3(n=x, k=3)][x, y]")]),
    ("sealed interface Item4 { val n: String }\ndata class Mov4(override val n: String, val k: Int) : Item4\ndata class Sho4(override val n: String) : Item4\nfun g4(a: Int): List<Item4>? = if (a < 0) null else listOf(Sho4(\"s\"), Mov4(\"m\", a))\nfun f(a: Int): String = \"\" + g4(a)?.filterIsInstance<Mov4>() + (g4(a)?.filterIsInstance<Sho4>()?.size ?: -1)", [(-1, "null-1"), (2, "[Mov4(n=m, k=2)]1")]),
    ("sealed interface Item5 { val n: String }\ndata class Mov5(override val n: String, val k: Int) : Item5\ndata class Sho5(override val n: String) : Item5\nfun f(a: Int): String { val s: Set<Item5> = setOf(Mov5(\"x\", a), Sho5(\"y\"), Mov5(\"x\", 1)); return \"\" + s.filterIsInstance<Mov5>() + arrayOf<Item5>(Sho5(\"z\"), Mov5(\"w\", a)).filterIsInstance<Sho5>() }", [(1, "[Mov5(n=x, k=1)][Sho5(n=z)]"), (2, "[Mov5(n=x, k=2), Mov5(n=x, k=1)][Sho5(n=z)]")]),
    ("open class Top6(val k: Int)\nopen class Mid6(k: Int) : Top6(k)\nclass Low6(k: Int) : Mid6(k)\nfun f(a: Int): String { val xs = listOf(Top6(a), Mid6(2), Low6(3)); return xs.filterIsInstance<Mid6>().map { it.k }.joinToString() + xs.filterIsInstance<Top6>().size + xs.filterIsInstance<Low6>().size }", [(1, "2, 331")]),
    ("interface Named7 { val n: String }\nopen class Any7\nclass Yes7(override val n: String) : Any7(), Named7\nfun f(a: Int): String { val xs: List<Any7> = listOf(Any7(), Yes7(\"y$a\")); return xs.filterIsInstance<Named7>().joinToString { it.n } }", [(4, "y4")]),
    ("sealed interface Item8 { val n: String }\ndata class Mov8(override val n: String, val k: Int) : Item8\ndata class Sho8(override val n: String) : Item8\nfun f(a: Int): String { val xs = mutableListOf<Item8>(Mov8(\"x\", a)); val ms = xs.filterIsInstance<Mov8>(); xs.add(Mov8(\"y\", 2)); return \"${ms.size}${xs.size}\" }", [(1, "12")]),
    ("sealed interface Item9 { val n: String }\ndata class Mov9(override val n: String, val k: Int) : Item9\ndata class Sho9(override val n: String) : Item9\nfun f(a: Int): String { var s = \"\"; fun src(): List<Item9> { s += \"r\"; return listOf(Mov9(\"x\", a), Sho9(\"y\")) }\n  for (m in src().filterIsInstance<Mov9>()) s += m.k\n  return s }", [(6, "r6")]),
    ("sealed interface Item10 { val n: String }\ndata class Mov10(override val n: String, val k: Int) : Item10\ndata class Sho10(override val n: String) : Item10\nfun f(a: Int): String { val xs: List<Item10> = listOf(Mov10(\"x\", a), Sho10(\"y\"), Mov10(\"z\", 9)); return \"\" + xs.asSequence().filterIsInstance<Mov10>().map { it.k }.toList() + xs.asSequence().filterIsInstance<Mov10>().first().n + xs.asSequence().map { it }.filterIsInstance<Sho10>().firstOrNull() }", [(5, "[5, 9]xSho10(n=y)")]),
    ("sealed interface Item11 { val n: String }\ndata class Mov11(override val n: String, val k: Int) : Item11\ndata class Sho11(override val n: String) : Item11\nfun f(a: Int): String { var i = 0; return generateSequence<Item11> { ++i; if (i > a) null else if (i % 2 == 0) Mov11(\"m$i\", i) else Sho11(\"s$i\") }.filterIsInstance<Mov11>().toList().joinToString { it.n } + i }", [(0, "1"), (1, "2"), (5, "m2, m46")]),
    ("sealed interface Item12 { val n: String }\ndata class Mov12(override val n: String, val k: Int) : Item12\ndata class Sho12(override val n: String) : Item12\nclass Box12(val xs: List<Item12>) { val ms = xs.filterIsInstance<Mov12>() }\nfun f(a: Int): String = Box12(listOf(Mov12(\"x\", a), Sho12(\"y\"))).ms.single().n", [(5, "x")]),
    ("sealed interface Item13 { val n: String }\ndata class Mov13(override val n: String, val k: Int) : Item13\ndata class Sho13(override val n: String) : Item13\ninline fun <reified T> only13(xs: List<Item13>): List<T> = xs.filterIsInstance<T>()\nfun f(a: Int): String = \"\" + only13<Mov13>(listOf(Mov13(\"x\", a), Sho13(\"y\"))).size", [(5, "1")]),
    ("sealed interface Item14 { val n: String }\ndata class Mov14(override val n: String, val k: Int) : Item14\ndata class Sho14(override val n: String) : Item14\nfun f(a: Int): String { val xs: List<Item14> = listOf(Mov14(\"x\", a), Sho14(\"y\")); val n = when (val m = xs.filterIsInstance<Mov14>().firstOrNull { it.k > 3 }) { null -> \"none\"; else -> m.n }; return n }", [(3, "none"), (4, "x")]),
    ("fun any15(xs: List<String>, p: (String) -> Boolean): Boolean = xs.any(p)\nfun f(a: Int): String = \"\" + any15(listOf(\"a\", \"b$a\")) { it.length > 2 } + any15(emptyList()) { true }", [(1, "falsefalse"), (11, "truefalse")]),
    ("fun f(a: Int): String { val p = { x: Int -> x > a }; val xs = listOf(1, 2, 3, 4); return \"${xs.any(p)} ${xs.all(p)} ${xs.none(p)} ${xs.count(p)} ${xs.filter(p)} ${xs.filterNot(p)} ${xs.firstOrNull(p)} ${xs.lastOrNull(p)} ${xs.indexOfFirst(p)} ${xs.indexOfLast(p)}\" }", [(0, "true true false 4 [1, 2, 3, 4] [] 1 4 0 3"), (2, "true false false 2 [3, 4] [1, 2] 3 4 2 3"), (9, "false false true 0 [] [1, 2, 3, 4] null null -1 -1")]),
    ("fun ap17(xs: List<Int>, g: (Int) -> String): List<String> = xs.map(g)\nfun f(a: Int): String { var n = a; return \"\" + ap17(listOf(1, 2)) { n += it; \"$n\" } + n }", [(5, "[6, 8]8")]),
    ("fun f(a: Int): String { val g: (Int) -> Int? = { if (it == a) null else it * 2 }; return \"${listOf(1, 2, 3).map(g)} ${listOf(1, 2, 3).mapNotNull(g)} ${listOf(1, 2, 3).firstNotNullOfOrNull(g)}\" }", [(1, "[null, 4, 6] [4, 6] 4"), (9, "[2, 4, 6] [2, 4, 6] 2")]),
    ("fun f(a: Int): String { val op = { s: Int, x: Int -> s * 2 + x }; return \"${listOf(1, 2, 3).fold(a, op)} ${intArrayOf(4, 5).fold(a, op)}\" }", [(0, "11 13"), (3, "35 25")]),
    ("fun f(a: Int): String { var s = \"\"; val g = { i: Int, x: String -> s += \"$i$x\" }; listOf(\"a\", \"b\").forEachIndexed(g); val h = { i: Int, x: String -> x + i * a }; return s + listOf(\"c\", \"d\").mapIndexed(h) + listOf(\"p\", \"q\").filterIndexed { i, _ -> i == a } }", [(0, "0a1b[c0, d0][p]"), (1, "0a1b[c0, d1][q]")]),
    ("fun f(a: Int): String { var s = \"\"; val g: (Int) -> Unit = { s += it }; listOf(a, 2).forEach(g); (1..3).forEach(g); intArrayOf(7, 8).forEach(g); return s }", [(5, "5212378")]),
    ("fun f(a: Int): String { val k = { x: Int -> x % a }; val v = { x: Int -> \"v$x\" }; val xs = listOf(1, 2, 3, 4); return \"${xs.groupBy(k)} ${xs.groupBy(k, v)} ${xs.groupBy(k) { it * 2 }} ${xs.associateBy(k)} ${xs.associateBy(k, v)} ${xs.distinctBy(k)} ${xs.groupBy({ it > a }, v)}\" }", [(2, "{1=[1, 3], 0=[2, 4]} {1=[v1, v3], 0=[v2, v4]} {1=[2, 6], 0=[4, 8]} {1=3, 0=4} {1=v3, 0=v4} [1, 2] {false=[v1, v2], true=[v3, v4]}"), (3, "{1=[1, 4], 2=[2], 0=[3]} {1=[v1, v4], 2=[v2], 0=[v3]} {1=[2, 8], 2=[4], 0=[6]} {1=4, 2=2, 0=3} {1=v4, 2=v2, 0=v3} [1, 2, 3] {false=[v1, v2, v3], true=[v4]}")]),
    ("fun f(a: Int): String { val k = { x: Int -> -x }; val xs = listOf(2, a, 3); return \"${xs.sortedBy(k)} ${xs.sortedByDescending(k)} ${xs.sumOf(k)} ${xs.maxOf(k)} ${xs.minOf(k)} ${xs.maxByOrNull(k)} ${xs.minBy(k)} ${xs.minOfOrNull(k)} ${xs.maxOfOrNull(k)}\" }", [(1, "[3, 2, 1] [1, 2, 3] -6 -1 -3 1 3 -3 -1"), (7, "[7, 3, 2] [2, 3, 7] -12 -2 -7 2 7 -7 -2")]),
    ("fun f(a: Int): String { val k = { x: Int -> listOf(x, a) }; val w = { x: Int -> \"w$x\" }; return \"${listOf(1, 2).flatMap(k)} ${listOf(1, 2).map(w)} ${listOf(1, 2).associate { it to w(it) }}\" }", [(4, "[1, 4, 2, 4] [w1, w2] {1=w1, 2=w2}")]),
    ("fun f(a: Int): String { val g: (Int) -> Int = { it + 1 }; val t: (Int) -> Boolean = { it > 2 }; return \"${a.let(g)} ${a.takeIf(t)} ${a.takeUnless(t)} ${a.also { }}\" }", [(1, "2 null 1 1"), (5, "6 5 null 5")]),
    ("fun n26(a: Int): String? = if (a < 0) null else \"s$a\"\nfun f(a: Int): String { val g: (String) -> Int = { it.length }; return \"${n26(a)?.let(g)}\" }", [(-1, "null"), (10, "3")]),
    ("class Rule27(val test: (Int) -> Boolean) { fun of(xs: List<Int>): List<Int> = xs.filter(test) }\nfun f(a: Int): String { val r = Rule27 { it % a == 0 }; return \"${r.of(listOf(1, 2, 3, 4, 6))} ${listOf(4, 5).any(r.test)}\" }", [(2, "[2, 4, 6] true"), (5, "[] true")]),
    ("fun f(a: Int): String { var p: (Int) -> Boolean = { it > 1 }; val x = listOf(1, 2, 3).filter(p); if (a > 0) p = { it < 2 }; return \"$x ${listOf(1, 2, 3).filter(p)}\" }", [(0, "[2, 3] [2, 3]"), (1, "[2, 3] [1]")]),
    ("fun f(a: Int): String { var p: (Int) -> Boolean = { true }; var s = \"\"; p = { s += it; p = { _ -> s += \"n\"; false }; true }; val r = listOf(1, 2, 3).filter(p); return \"$s $r\" + a }", [(1, "123 [1, 2, 3]1")]),
    ("fun mk30(a: Int, log: MutableList<String>): (Int) -> Boolean { log.add(\"mk\"); return { log.add(\"t$it\"); it > a } }\nfun src30(log: MutableList<String>): List<Int> { log.add(\"src\"); return listOf(1, 2, 3) }\nfun f(a: Int): String { val log = mutableListOf<String>(); val r = src30(log).filter(mk30(a, log)); return \"$r $log\" }", [(1, "[2, 3] [src, mk, t1, t2, t3]")]),
    ("fun g31(a: Int): List<Int>? = if (a < 0) null else List(a) { it }\nfun f(a: Int): String { val p = { x: Int -> x > 0 }; return \"${g31(a)?.filter(p)} ${g31(a)?.any(p)} ${g31(a)?.groupBy(p)}\" }", [(-1, "null null null"), (0, "[] false {}"), (3, "[1, 2] true {false=[0], true=[1, 2]}")]),
    ("fun f(a: Int): String { val p: (String) -> String = { \"<$it>\" }; return \"${listOf(\"a\", \"b$a\").map(p)} ${listOf(\"x\", \"y\").joinToString(\"|\") { p(it) }}\" }", [(2, "[<a>, <b2>] <x>|<y>")]),
    ("fun f(a: Int): String { val p = { c: Char -> c == 'a' }; val m = { c: Char -> c.code + a }; return \"${\"banana\".count(p)} ${\"banana\".filter(p)} ${\"ab\".map(m)} ${\"xab\".indexOfFirst(p)}\" }", [(1, "3 aaa [98, 99] 1")]),
    ("fun f(a: Int): String { val g: (Int) -> List<Int> = { List(it) { i -> i } }; return \"${setOf(1, a).flatMap(g)} ${(a downTo 1 step 2).map(g)}\" }", [(1, "[0] [[0]]"), (4, "[0, 0, 1, 2, 3] [[0, 1, 2, 3], [0, 1]]")]),
    ("fun tw35(x: Int): Int = x * 2\nfun f(a: Int): String { val g = ::tw35; return \"${listOf(1, a).map(g)} ${listOf(1, a).maxOfOrNull(::tw35)}\" }", [(4, "[2, 8] 8")]),
    ("fun f(a: Int): String { val g: (Int) -> Int = { 6 / it }; return try { \"${listOf(3, a).map(g)}\" } catch (e: ArithmeticException) { \"thrown\" } }", [(0, "thrown"), (2, "[2, 3]")]),
    ("data class Ver37(val parts: List<String>)\ndata class Film37(val versions: List<Ver37>)\nfun play37(m: Film37, resumed: (String) -> Boolean): Ver37? = m.versions.firstOrNull { version -> version.parts.any(resumed) } ?: m.versions.firstOrNull()\nfun f(a: Int): String = \"\" + play37(Film37(listOf(Ver37(listOf(\"a\")), Ver37(listOf(\"b\", \"c$a\"))))) { it == \"c1\" }", [(1, "Ver37(parts=[b, c1])"), (2, "Ver37(parts=[a])")]),
    ("fun f(a: Int): String { val p = { x: Int -> x > a }; val seq = listOf(1, 2, 3).asSequence().filter(p).map { it * 2 }.toList(); return \"$seq ${listOf(1, 2, 3).asSequence().first(p)}\" }", [(1, "[4, 6] 2")]),
    ("fun f(a: Int): String { val p = { x: Int -> x > a }; fun cnt(p: (Int) -> Boolean): Int = listOf(1, 2, 3).count(p)\n  return \"${cnt { !p(it) }} ${cnt(p)}\" }", [(1, "1 2"), (2, "2 1")]),
    ("fun f(a: Int): String { val xs = IntArray(a) { it + 5 }; return \"${xs.firstOrNull()} ${xs.lastOrNull()} ${xs.firstOrNull() ?: -1}\" }", [(0, "null null -1"), (1, "5 5 5"), (3, "5 7 5")]),
    ("fun f(a: Int): String { val s = Array(a) { \"s$it\" }; val d = DoubleArray(a) { it / 2.0 }; val b = BooleanArray(a) { it == 0 }; val l = LongArray(a) { it * 5000000000L }; return \"${s.firstOrNull()} ${s.lastOrNull()} ${d.lastOrNull()} ${b.firstOrNull()} ${b.lastOrNull()} ${l.lastOrNull()}\" }", [(0, "null null null null null null"), (1, "s0 s0 0.0 true true 0"), (2, "s0 s1 0.5 true false 5000000000")]),
    ("fun f(a: Int): String { val c = CharArray(a) { 'a' + it }; val b = ByteArray(a) { (it - 1).toByte() }; return \"${c.firstOrNull()} ${c.lastOrNull()} ${b.firstOrNull()} ${b.lastOrNull()}\" }", [(0, "null null null null"), (1, "a a -1 -1"), (3, "a c -1 1")]),
    ("fun g43(a: Int): IntArray? = if (a < 0) null else IntArray(a) { it }\nfun f(a: Int): String { var s = \"\"; fun m(): IntArray { s += \"m\"; return intArrayOf(a, 2) }; return \"${g43(a)?.firstOrNull()} ${g43(a)?.lastOrNull()} ${m().firstOrNull()}${m().lastOrNull()}$s\" }", [(-1, "null null -12mm"), (0, "null null 02mm"), (4, "0 3 42mm")]),
    ("fun f(a: Int): String { val xs = arrayOf<String?>(null, \"x$a\"); return \"${xs.firstOrNull()} ${xs.lastOrNull()}\" }", [(2, "null x2")]),
    ("fun List<Long>.any(p: (Long) -> Boolean): Boolean = !p(this[0])\nfun f(a: Int): String { val p = { x: Long -> x > 0 }; return \"${listOf(a.toLong(), 2L).any(p)}\" }", [(1, "false"), (-1, "true")]),
    ("class Reg46(val n: Int) { fun forEach(g: (Int) -> Unit) { g(n); g(-n) }\n  fun let(g: (Int) -> Int): Int = g(n * 100) }\nfun f(a: Int): String { var s = \"\"; val g: (Int) -> Unit = { s += it }; val h = { x: Int -> x + 1 }; Reg46(a).forEach(g); return s + Reg46(a).let(h) }", [(3, "3-3301")]),
    ("object Own47 { fun filter(p: (Int) -> Boolean): Boolean = p(7)\n  fun map(p: (Int) -> Boolean): String = \"m${p(1)}\" }\nfun f(a: Int): String { val p = { x: Int -> x > a }; return \"${Own47.filter(p)}${Own47.map(p)}\" }", [(3, "truemfalse"), (0, "truemtrue")]),
    ("fun f(a: Int): String { val g = { x: Int -> x * 3 }; val h: Int.() -> String = { \"h${this + 1}\" }; return \"${a.run(g)} ${a.run(h)} ${a.let(h)}\" }", [(4, "12 h5 h5")]),
    ("class Acc49(var n: Int) { fun add(k: Int) { n += k } }\nfun f(a: Int): String { val g: Acc49.() -> Unit = { add(5); n *= 2 }; val h: (Acc49) -> Unit = { it.add(1) }; return \"${Acc49(a).apply(g).n} ${Acc49(a).also(h).also(h).n}\" }", [(2, "14 4")]),
    ("class Thr50(val min: Int, val test: (Int) -> Boolean) { fun of(xs: List<Int>): String { val own = xs.filter(test); return \"$own ${xs.count(this.test)} ${xs.map { it * min }.any(test)}\" } }\nfun f(a: Int): String = Thr50(a) { it > 4 }.of(listOf(1, 5, 9))", [(1, "[5, 9] 2 true"), (3, "[5, 9] 2 true")]),
    ("fun f(a: Int): String { var s = \"\"; var xs = listOf(1, 2); fun pick(): (Int) -> Boolean { xs = listOf(7); s += \"p\"; return { it >= a } }; val r = xs.filter(pick()); return \"$r $s $xs\" }", [(2, "[2] p [7]")]),
    ("fun f(a: Int): String { val fs: List<(Int) -> Int> = listOf({ it + 1 }, { it * 10 }); return \"${listOf(1, a).map(fs[1])} ${fs.map { g -> listOf(1, a).sumOf(g) }}\" }", [(3, "[10, 30] [6, 40]")]),
    ("fun f(a: Int): String { var s = \"\"; val g: (Int) -> Unit = { s += it }; fun e(): (Int) -> Unit { s += \"e\"; return g }; for (i in 1..2) (i..3).forEach(g); (1..2).forEach(e()); return s + a }", [(0, "12323e120")]),
    ("fun pos54(a: Int): (Int) -> Boolean = { it > a }\nfun g54(a: Int): List<Int>? = if (a < 0) null else listOf(1, 2, 3)\nfun f(a: Int): String { var n = 0; fun t(): (Int) -> Boolean { ++n; return pos54(a) }; return \"${g54(a)?.filter(t())} ${g54(a)?.any(t())} $n\" }", [(-1, "null null 0"), (1, "[2, 3] true 2")]),
    ("fun f(a: Int): String { val p = { x: Int -> x > a }; val m = mapOf(1 to \"x\", 5 to \"y\"); return \"${m.filterKeys(p)}\" }", [(0, "{1=x, 5=y}"), (4, "{5=y}")]),
    ("fun f(a: Int): String { val it = { x: Int -> x + a }; return \"${listOf(1, 2).map(it)}\" }", [(0, "[1, 2]"), (4, "[5, 6]")]),
    ("fun f(a: Int): String { val argument = { x: Int -> { y: Int -> x + y } }; return \"${listOf(1, 2).map(argument).map { h -> h(a) }}\" }", [(0, "[1, 2]"), (4, "[5, 6]")]),
    ("fun f(a: Int): String { val f: (Int) -> Int = { it * a }; val g = { x: Int -> listOf(x, 1).map(f).sum() }; return \"${listOf(1, 2).map(g)}\" }", [(0, "[0, 0]"), (4, "[8, 12]")]),
    ("fun f(a: Int): String { val f: (Long) -> Long = { it * 2 }; return \"${listOf(1L, a.toLong()).map(f)} ${listOf(1L, 2L).sumOf(f)}\" }", [(0, "[2, 0] 6"), (4, "[2, 8] 6")]),
    ("fun f(a: Int): String { val g: (Pair<Int, String>) -> Int = { (n, s) -> n + s.length }; return \"${listOf(a to \"xyz\").map(g)}\" }", [(0, "[3]"), (4, "[7]")]),
    ("fun f(a: Int): String { val g: (Int) -> String = { \"$it\" }; val xs = ArrayList<Int>(); xs.add(a); return xs.map(g).joinToString(\"-\") }", [(0, "0"), (4, "4")])
  ];

  private static IEnumerable<TestCaseData> Calls()
    => _snippets.SelectMany((snippet, index) => snippet.Calls.Select(call => new TestCaseData(snippet.Source, call.Argument, call.Expected).SetArgDisplayNames($"{index}", $"{call.Argument}")));

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [TestCaseSource(nameof(Calls))]
  public void TheValue_IsKotlincs(string source, int argument, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [argument])), Is.EqualTo(expected));

  /// <summary>Every snippet in one module, its <c>f</c> numbered, as compiled C#.</summary>
  [Test]
  public void InCSharp_TheValuesAreKotlincs() {
    var source = string.Join("\n", _snippets.Select((snippet, index) => snippet.Source.Replace("fun f(", $"fun f{index}(", StringComparison.Ordinal)));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content, false);
    Assert.Multiple(() => {
      foreach (var (snippet, index) in _snippets.Select((snippet, index) => (snippet, index)))
        foreach (var (argument, expected) in snippet.Calls)
          Assert.That(compiled.Method($"f{index}").Invoke(null, [argument]), Is.EqualTo(expected), $"{snippet.Source} of {argument}");
    });
  }

  [TestCase("open class A\nclass B : A()\nfun f(a: Int): Int = listOf<A?>(B(), null).filterIsInstance<B?>().size + a", "PLY1640", "filterIsInstance of a nullable type")]
  [TestCase("fun f(a: Int): Int = listOf(\"x\").filterIsInstance<String>().size + a", "PLY1640", "a type test or a cast to")]
  [TestCase("open class A\nclass B : A()\nfun f(a: Int): Int = listOf<A>(B()).filterIsInstance(B::class.java).size + a", "PLY1620", "the member 'filterIsInstance'")]
  [TestCase("fun p(a: Int): (Int) -> Boolean = { it > a }\nfun f(a: Int): Int = listOf(1, 2).asSequence().filter(p(a)).toList().size", "PLY16", "asSequence")]
  [TestCase("fun p(a: Int): (Int) -> Boolean = { it > a }\nfun f(a: Int): Int { var n = a; return (1..n).filter(p(a)).size }", "PLY1630", "a range of variables before a function value")]
  [TestCase("fun p(a: Int): (Int, Int) -> Int = { x, y -> x + y + a }\nfun f(a: Int): Int { var n = a; return listOf(1, 2).fold(n, p(a)) }", "PLY1630", "fold with a function value that is no val or parameter")]
  [TestCase("fun f(a: Int): Int { var n = a; val g = { k: Int, v: Int -> n += k * v }; mapOf(1 to a).forEach(g); return n }", "PLY1630", "the lambda of forEach takes 1 parameters")]
  public void OutsideTheSubset_IsRefused(string source, string code, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(code).And.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
