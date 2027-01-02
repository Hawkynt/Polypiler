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
/// Which function of a name a call with a receiver means: a method of the class and then an extension of the program before the
/// library's that is inlined (#4493), a member of a library's type before an extension of the program (#4553).
/// </summary>
[TestFixture]
public sealed class KotlinDeclaredFunctionsTests {

  /// <summary>The snippets, each with what <c>f(1)</c> gives under <c>kotlinc</c> 2.4.21 on JDK 27.</summary>
  private static readonly TestCaseData[] _snippets = [
    new TestCaseData("fun List<Int>.map(g: (Int) -> Int): Int = g(size)\n\nfun f(a: Int): String = \"${listOf(a, 2).map { it * 7 }}\"", "14").SetArgDisplayNames("lambda: an extension of a list"),
    new TestCaseData("fun List<Int>.joinToString(): String = \"mine\"\n\nfun f(a: Int): String = listOf(a, 2).joinToString() + listOf(\"x\", \"y\").joinToString() + listOf(a, 3).joinToString(\"-\")", "minex, y1-3").SetArgDisplayNames("lambda: joinToString without arguments"),
    new TestCaseData("class P(val n: Int) {\n  fun map(g: (Int) -> Int): Int = g(n)\n  fun let(g: (Int) -> Int): Int = g(n) + 100\n  fun fold(s: Int, g: (Int, Int) -> Int): Int = g(s, n)\n  fun first(g: (Int) -> Boolean): Boolean = g(n)\n  fun use(g: (Int) -> Int): Int = g(n) * 2\n}\n\nfun f(a: Int): String { val p = P(a + 3); return \"${p.map { b -> b * 3 }} ${p.let { it }} ${p.fold(10) { x, y -> x - y }} ${p.first { it > 3 }} ${p.use { it + 1 }}\" }", "12 104 6 true 10").SetArgDisplayNames("lambda: methods of a class"),
    new TestCaseData("class P(val n: Int) {\n  fun map(g: (Int) -> Int): Int = g(n)\n  fun let(g: (Int) -> Int): Int = g(n) + 100\n  fun fold(s: Int, g: (Int, Int) -> Int): Int = g(s, n)\n  fun first(g: (Int) -> Boolean): Boolean = g(n)\n  fun use(g: (Int) -> Int): Int = g(n) * 2\n}\n\nfun f(a: Int): String { val p = P(a); return \"${p.map({ it + 5 })} ${p.fold(1, { x, y -> x + y })}\" }", "6 2").SetArgDisplayNames("lambda: a method with a lambda in parentheses"),
    new TestCaseData("class P(val n: Int) {\n  fun map(g: (Int) -> Int): Int = g(n)\n  fun let(g: (Int) -> Int): Int = g(n) + 100\n  fun fold(s: Int, g: (Int, Int) -> Int): Int = g(s, n)\n  fun first(g: (Int) -> Boolean): Boolean = g(n)\n  fun use(g: (Int) -> Int): Int = g(n) * 2\n}\nfun dbl(x: Int): Int = x * 2\n\nfun f(a: Int): String { val p = P(a + 1); return \"${p.map(::dbl)} ${listOf(1, a).map(::dbl)}\" }", "4 [2, 2]").SetArgDisplayNames("lambda: a method with a reference"),
    new TestCaseData("class P(val n: Int) {\n  fun map(g: (Int) -> Int): Int = g(n)\n  fun let(g: (Int) -> Int): Int = g(n) + 100\n  fun fold(s: Int, g: (Int, Int) -> Int): Int = g(s, n)\n  fun first(g: (Int) -> Boolean): Boolean = g(n)\n  fun use(g: (Int) -> Int): Int = g(n) * 2\n}\n\nfun f(a: Int): String { val p = P(a); return \"${p.also { }.n} ${p.run { n + 1 }} ${p.takeIf { it.n > 5 } == null}\" }", "1 2 true").SetArgDisplayNames("lambda: the library for what the class lacks"),
    new TestCaseData("fun List<Int>.map(g: (Int) -> Int): Int = g(size)\nfun String.filter(g: (Char) -> Boolean): Int = 9\n\nfun f(a: Int): String = \"${listOf(\"a\", \"b\").map { it + a }} ${listOf(a, 2).filter { it > 1 }} ${\"abc\".filter { it > 'a' }}\"", "[a1, b1] [2] 9").SetArgDisplayNames("lambda: the library for another receiver"),
    new TestCaseData("fun List<Int>.map(k: Int, g: (Int) -> Int): Int = g(k)\nfun List<Int>.any(): Int = 77\n\nfun f(a: Int): String = \"${listOf(a, 2).map { it * 7 }} ${listOf(a).map(4) { it * 2 }} ${listOf(a).any { it > 0 }} ${listOf(a).any()}\"", "[7, 14] 8 true 77").SetArgDisplayNames("lambda: the library for other parameters"),
    new TestCaseData("open class A(val n: Int)\nclass B(n: Int) : A(n)\nfun A.let(g: (Int) -> Int): Int = g(n)\n\nfun f(a: Int): String = \"${B(a + 4).let { it * 2 }}\"", "10").SetArgDisplayNames("lambda: a supertype of the receiver"),
    new TestCaseData("open class A(val n: Int) { fun map(g: (Int) -> Int): Int = g(n) }\nclass B(n: Int) : A(n)\n\nfun f(a: Int): String = \"${B(a + 4).map { it * 2 }}\"", "10").SetArgDisplayNames("lambda: an inherited method"),
    new TestCaseData("class A(val n: Int) { fun map(g: (Int) -> Int): Int = g(n) }\nfun A.map(g: (Int) -> Int): Int = -1\n\nfun f(a: Int): String = \"${A(a).map { it + 1 }}\"", "2").SetArgDisplayNames("lambda: a method wins over an extension"),
    new TestCaseData("class A(val n: Int) { fun map(k: Int): Int = k }\nfun A.map(g: (Int) -> Int): Int = g(n)\n\nfun f(a: Int): String = \"${A(a).map { it + 1 }} ${A(a).map(8)}\"", "2 8").SetArgDisplayNames("lambda: an extension where the method takes others"),
    new TestCaseData("class P(val n: Int) {\n  fun map(g: (Int) -> Int): Int = g(n)\n  fun let(g: (Int) -> Int): Int = g(n) + 100\n  fun fold(s: Int, g: (Int, Int) -> Int): Int = g(s, n)\n  fun first(g: (Int) -> Boolean): Boolean = g(n)\n  fun use(g: (Int) -> Int): Int = g(n) * 2\n}\nfun mk(a: Int): P? = if (a > 0) P(a) else null\nfun List<Int>.filter(g: (Int) -> Boolean): Int = 5\n\nfun f(a: Int): String { val l: List<Int>? = if (a > 0) listOf(a) else null; return \"${mk(a)?.map { it + 1 }} ${mk(-a)?.map { it + 1 }} ${l?.filter { it > 9 }}\" }", "2 null 5").SetArgDisplayNames("lambda: a safe call"),
    new TestCaseData("fun Int?.let(g: (Int) -> Int): Int = if (this == null) -1 else g(this)\n\nfun f(a: Int): String { val x: Int? = if (a > 0) null else a; val y: Int? = if (a > 0) a else null; return \"${x.let { it + 1 }} ${y.let { it + 1 }}\" }", "-1 2").SetArgDisplayNames("lambda: an extension of a nullable type"),
    new TestCaseData("class R(var log: String) { fun use(g: (String) -> Unit) { g(log); log = \"used\" } }\nfun List<Int>.count(g: (Int) -> Boolean): String = \"c\" + g(this[0])\n\nfun f(a: Int): String { val r = R(\"r\"); var s = \"\"; r.use { s += it }; return \"$s ${r.log} ${listOf(a).count { it > 0 }}\" }", "r used ctrue").SetArgDisplayNames("lambda: sortedWith, count and use"),
    new TestCaseData("class P(val n: Int) {\n  fun map(g: (Int) -> Int): Int = g(n)\n  fun let(g: (Int) -> Int): Int = g(n) + 100\n  fun fold(s: Int, g: (Int, Int) -> Int): Int = g(s, n)\n  fun first(g: (Int) -> Boolean): Boolean = g(n)\n  fun use(g: (Int) -> Int): Int = g(n) * 2\n}\n\nfun f(a: Int): String = \"${P(a).fold(s = 3) { x, y -> x * 10 + y }}\"", "31").SetArgDisplayNames("lambda: two arguments and a name"),
    new TestCaseData("class G(val n: Int) { fun <T> map(g: (Int) -> T): T = g(n) }\n\nfun f(a: Int): String = G(a).map { \"v$it\" }", "v1").SetArgDisplayNames("lambda: a generic method"),
    new TestCaseData("interface I { fun map(g: (Int) -> Int): Int }\nclass C(val n: Int) : I { override fun map(g: (Int) -> Int): Int = g(n) + 1 }\n\nfun f(a: Int): String { val i: I = C(a); return \"${i.map { it * 10 }}\" }", "11").SetArgDisplayNames("lambda: an interface"),
    new TestCaseData("var c = 0\nclass P(val n: Int) { fun map(g: (Int) -> Int): Int = g(n) }\nfun mk(): P { c++; return P(c) }\n\nfun f(a: Int): String = \"${mk().map { it + 10 }} ${mk().map { it + 10 }} $c\"", "11 12 2").SetArgDisplayNames("lambda: the call evaluated once"),
    new TestCaseData("fun List<Int>.map(g: (Int) -> Int): Int = g(size)\nfun List<Int>.twice(): Int = map { it * 2 }\nclass P(val n: Int) { fun map(g: (Int) -> Int): Int = g(n); fun go(): Int = map { it + 1 } + this.map { it } }\n\nfun f(a: Int): String = \"${listOf(a, 2, 3).twice()} ${P(a).go()}\"", "6 3").SetArgDisplayNames("lambda: in an extension and a method without a receiver"),
    new TestCaseData("fun IntArray.map(g: (Int) -> Int): Int = g(size)\nfun Set<Int>.any(g: (Int) -> Boolean): Int = size\nfun Map<Int, Int>.filterKeys(g: (Int) -> Boolean): Int = size\nfun Map<Int, Int>.mapValues(g: (Int) -> Int): Int = g(size)\n\nfun f(a: Int): String = \"${intArrayOf(a, 2).map { it + 5 }} ${setOf(a).any { it > 4 }} ${mapOf(a to 1).filterKeys { it > 4 }} ${mapOf(a to 1).mapValues { it + 3 }}\"", "7 1 1 4").SetArgDisplayNames("lambda: an array, a set and a map"),
    new TestCaseData("fun String.hashCode(): Int = 42\nfun Double.toInt(): Int = 43\n\nfun f(a: Int): String = \"${\"a\".hashCode()} ${(a + 0.5).toInt()}\"", "97 1").SetArgDisplayNames("member: of a String and a Double"),
    new TestCaseData("fun String.hashCode(seed: Int): Int = seed\nfun Int.toString(s: String): String = s + this\nfun Int.plus(s: String): String = s + this\nfun Int.compareTo(s: String): Int = 55\n\nfun f(a: Int): String = \"${\"a\".hashCode(3)} ${a.toString(\"x\")} ${a.plus(\"y\")} ${a + 2} ${a.compareTo(\"\")} ${a.toString()}\"", "3 x1 y1 3 55 1").SetArgDisplayNames("member: other parameters"),
    new TestCaseData("fun String?.hashCode(): Int = 42\nfun Int?.toLong(): Long = 9L\n\nfun f(a: Int): String { val s: String? = if (a > 0) null else \"b\"; val n: Int? = if (a > 0) null else 1; return \"${s.hashCode()} ${n.toLong()} ${\"a\".hashCode()} ${a.toLong()}\" }", "42 9 97 1").SetArgDisplayNames("member: a nullable receiver"),
    new TestCaseData("fun DoubleArray.contentHashCode(): Int = 5\nfun Double.isNaN(): Boolean = true\nfun String.trim(): String = \"mine\"\nfun Int.countOneBits(): Int = 99\nfun String.isEmpty(): Boolean = true\nfun Int.toUInt(): Int = 3\n\nfun f(a: Int): String = \"${doubleArrayOf(1.0).contentHashCode()} ${1.5.isNaN()} ${\" x \".trim()} ${a.countOneBits()} ${\"q\".isEmpty()} ${a.toUInt()}\"", "5 true mine 99 true 3").SetArgDisplayNames("member: an extension of the library"),
    new TestCaseData("fun String.hashCode(): Int = 42\nfun String.h(): Int = hashCode() + this.hashCode()\nfun Int.inv(): Int = 1000\nfun Int.i(): Int = inv()\n\nfun f(a: Int): String = \"${\"a\".h()} ${a.i()}\"", "194 -2").SetArgDisplayNames("member: inside the body of another extension"),
    new TestCaseData("fun Int.plus(o: Int): Int = 1\nfun Int.shl(o: Int): Int = 2\nfun Int.and(o: Int): Int = 3\nfun Int.toLong(): Long = 4L\nfun Int.inv(): Int = 5\nfun Int.toChar(): Char = 'z'\nfun Int.compareTo(o: Int): Int = 7\nfun Int.unaryMinus(): Int = 8\n\nfun f(a: Int): String = \"${a + 2} ${a.shl(3)} ${a.and(1)} ${a.toLong()} ${a.inv()} ${(a + 64).toChar()} ${a and 3} ${a + 1} ${-a}\"", "3 8 1 1 -2 A 1 2 -1").SetArgDisplayNames("member: of an Int"),
    new TestCaseData("fun Boolean.not(): Int = 1\nfun Boolean.and(o: Boolean): Int = 2\nfun Char.plus(o: Int): Int = 3\nfun Char.minus(o: Char): Int = 400\nfun Char.toInt(): Int = 5\n\nfun f(a: Int): String { val t = a > 0; val c = if (t) 'c' else 'd'; return \"${!t} ${t and false} ${c + 1} ${c - 'a'}\" }", "false false d 2").SetArgDisplayNames("member: of a Boolean and a Char"),
    new TestCaseData("fun String.length(): Int = 1\nfun String.get(i: Int): Int = 2\nfun String.plus(o: Int): Int = 3\nfun String.compareTo(o: String): Int = 4\nfun String.subSequence(x: Int, y: Int): Int = 5\nfun String.substring(x: Int): Int = 6\nfun String.toString(): String = \"no\"\nfun String.equals(o: String): Int = 8\n\nfun f(a: Int): String = \"${\"ab\".length()} ${\"ab\"[a]} ${\"ab\" + a} ${\"ab\" < \"b\"} ${\"abc\".substring(a)} ${\"ab\".toString()} ${\"ab\" == \"b\"}\"", "1 b ab1 true 6 ab false").SetArgDisplayNames("member: of a String"),
    new TestCaseData("fun List<Int>.contains(o: Int): Boolean = false\nfun List<Int>.indexOf(o: Int): Int = 99\nfun List<Int>.isEmpty(): Boolean = true\nfun List<Int>.subList(x: Int, y: Int): Int = 4\nfun List<Int>.get(i: Int): Int = 5\n\nfun f(a: Int): String { val l = listOf(a, 7); return \"${l.contains(7)} ${l.indexOf(7)} ${l.isEmpty()} ${l[0]} ${7 in l}\" }", "true 1 false 1 true").SetArgDisplayNames("member: of a list"),
    new TestCaseData("fun MutableList<Int>.add(o: Int): Int = 1\nfun MutableList<Int>.removeAt(o: Int): Int = 2\nfun MutableList<Int>.clear(): Int = 3\n\nfun f(a: Int): String { val l = mutableListOf(a, 7, 8); l.add(9); val r = l.removeAt(1); val s = \"$l $r\"; l.clear(); return \"$s $l\" }", "[1, 8, 9] 7 []").SetArgDisplayNames("member: of a mutable list"),
    new TestCaseData("fun Map<Int, Int>.containsKey(o: Int): Boolean = false\nfun Map<Int, Int>.isEmpty(): Boolean = true\nfun Map<Int, Int>.get(o: Int): Int = 5\nfun Set<Int>.contains(o: Int): Boolean = false\n\nfun f(a: Int): String { val m = mapOf(a to 2); return \"${m.containsKey(a)} ${m.isEmpty()} ${m[a]} ${setOf(a).contains(a)}\" }", "true false 2 true").SetArgDisplayNames("member: of a map and a set"),
    new TestCaseData("fun List<Int>.sum(): Int = -1\nfun List<Int>.reversed(): Int = -2\nfun List<Int>.last(): Int = -3\nfun Map<Int, Int>.toList(): Int = -4\nfun List<Int>.isNotEmpty(): Int = -5\nfun IntArray.sum(): Int = -6\nfun List<Int>.first(): Int = -7\n\nfun f(a: Int): String { val l = listOf(a, 2); return \"${l.sum()} ${l.last()} ${mapOf(a to 2).toList()} ${l.isNotEmpty()} ${intArrayOf(a).sum()} ${l.first()}\" }", "-1 -3 -4 -5 -6 -7").SetArgDisplayNames("member: extensions of the library on collections"),
    new TestCaseData("val String.length: Int get() = 99\nval List<Int>.size: Int get() = 98\nval IntArray.size: Int get() = 97\nval Map<Int, Int>.size: Int get() = 96\nval Char.code: Int get() = 95\nval String.indices: Int get() = 94\nval List<Int>.lastIndex: Int get() = 93\n\nfun f(a: Int): String = \"${\"ab\".length} ${listOf(a).size} ${intArrayOf(a).size} ${mapOf(a to 1).size} ${'a'.code} ${\"ab\".indices} ${listOf(a).lastIndex}\"", "2 1 1 1 95 94 93").SetArgDisplayNames("member: a property"),
    new TestCaseData("fun List<Int>.contains(o: String): Int = 7\nfun Int.plus(o: List<Int>): Int = 8\nfun Map<Int, Int>.get(o: String): Int = 9\n\nfun f(a: Int): String = \"${listOf(a).contains(\"x\")} ${a.plus(listOf(1))} ${mapOf(a to 1).get(\"q\")} ${listOf(a).contains(a)} ${mapOf(a to 1).get(a)}\"", "7 8 9 true 1").SetArgDisplayNames("member: a parameter of a wider or another type"),
    new TestCaseData("enum class E { A, B }\ndata class D(val n: Int)\nfun E.compareTo(o: E): Int = 50\nfun D.hashCode(): Int = 51\nfun D.toString(): String = \"no\"\nfun D.copy(): Int = 3\n\nfun f(a: Int): String = \"${E.B > E.A} ${D(a)} ${D(a).copy()}\"", "true D(n=1) D(n=1)").SetArgDisplayNames("member: an enum and a data class"),
    new TestCaseData("class P(val n: Int) { fun map(g: (Int) -> Int): P = P(g(n)); fun filter(g: (Int) -> Boolean): P = if (g(n)) this else P(-1) }\n\nfun f(a: Int): String = \"${P(a).map { it + 1 }.filter { it > 0 }.map { it * 5 }.map { it - 1 }.filter { it > 90 }.n}\"", "-1").SetArgDisplayNames("lambda: a chain of them"),
    new TestCaseData("var s = \"\"\nfun List<Int>.forEach(g: (Int) -> Unit) { s += \"mine\"; g(this[0]) }\n\nfun f(a: Int): String { listOf(a, 2).forEach { s += it }; return s }", "12").SetArgDisplayNames("lambda: forEach of a list and of a map"),
    new TestCaseData("interface I { fun map(g: (Int) -> Int): Int }\n\nfun f(a: Int): String { class L(val n: Int) { fun filter(g: (Int) -> Boolean): Boolean = g(n) }; val o = object : I { override fun map(g: (Int) -> Int): Int = g(40) }; return \"${L(a).filter { it > 3 }} ${o.map { it + a }}\" }", "false 41").SetArgDisplayNames("lambda: a local class and an object expression"),
    new TestCaseData("object O { fun map(g: (Int) -> Int): Int = g(4) }\nclass C { companion object { fun filter(g: (Int) -> Boolean): Boolean = g(4) } }\n\nfun f(a: Int): String = \"${O.map { it + a }} ${C.filter { it > a }}\"", "5 true").SetArgDisplayNames("lambda: an object and a companion"),
    new TestCaseData("fun List<Int>.sortedWith(c: Comparator<Int>): Int = 5\n\nfun f(a: Int): String = \"${listOf(3, a).sortedWith(compareBy { it })} ${listOf(\"b\", \"a\").sortedWith(compareBy { it })}\"", "5 [a, b]").SetArgDisplayNames("lambda: sortedWith of the program"),
    new TestCaseData("class C(val k: Int) { fun List<Int>.map(g: (Int) -> Int): Int = g(size) + k; fun go(): Int = listOf(1, 2).map { it * 10 } }\n\nfun f(a: Int): String = \"${C(a).go()} ${listOf(a).map { it * 10 }}\"", "21 [10]").SetArgDisplayNames("lambda: an extension of the class around"),
    new TestCaseData("fun List<Int>.contains(o: Int, p: Int = 3): Int = p\nfun String.hashCode(p: Int = 3): Int = p\n\nfun f(a: Int): String = \"${listOf(a).contains(a)} ${listOf(a).contains(a, 8)} ${\"a\".hashCode()} ${\"a\".hashCode(6)}\"", "true 8 97 6").SetArgDisplayNames("member: a default of the extension"),
    new TestCaseData("fun List<Int>.indexOf(o: Int): Int = 99\nfun List<Int>.contains(what: Int): Int = 98\n\nfun f(a: Int): String = \"${listOf(a).indexOf(a)} ${listOf(a).contains(what = a)}\"", "0 98").SetArgDisplayNames("member: a name of an argument"),
    new TestCaseData("fun Long.compareTo(o: Long): Int = 9\nfun Long.and(o: Long): Long = 9L\nfun UInt.shl(n: Int): Int = 9\nfun Short.and(o: Short): Int = 9\n\nfun f(a: Int): String { val l = a.toLong(); return \"${l.and(3)} ${a.toUInt().shl(2)} ${a.toShort().and(1.toShort())}\" }", "1 4 9").SetArgDisplayNames("member: a wider argument"),
    new TestCaseData("fun IntArray.get(i: Int): Int = 9\nfun IntArray.contains(i: Int): Boolean = false\nfun IntArray.toList(): Int = 8\n\nfun f(a: Int): String { val x = intArrayOf(a, 5); return \"${x.get(1)} ${x[1]} ${x.contains(5)} ${x.toList()}\" }", "5 5 false 8").SetArgDisplayNames("member: an array"),
    new TestCaseData("const val L = 2L\nfun Int.and(o: Long): Int = 1\nfun Int.shl(o: Long): Int = 2\nfun Int.g(o: Int): Int = 3\nfun Int.g(o: Long): Int = 4\nfun List<Int>.first(o: Long): Int = 5\n\nfun f(a: Int): String = \"${a.and(1L)} ${a.and(L)} ${a.shl(1L)} ${a.and(-1)} ${a.g(1)} ${listOf(a).first(1L)}\"", "1 1 2 1 3 5").SetArgDisplayNames("member: constants of another type"),
    new TestCaseData("var s = \"\"\nfun String.equals(o: String): Int = 1\nfun List<Int>.forEach(g: (Int) -> Unit) { s += \"mine\" }\nfun List<Int>.containsAll(o: List<Int>): Int = 2\nfun List<Int>.containsAll(o: Int): Int = 3\nfun List<Int>.contains(g: (Int) -> Boolean): Int = 4\n\nfun f(a: Int): String { listOf(a, 2).forEach { s += it }; return \"$s ${\"a\".equals(\"b\")} ${listOf(a).containsAll(5)} ${listOf(a).contains { it > 0 }}\" }", "12 false 3 4").SetArgDisplayNames("member: equals, a lambda and a collection"),
    new TestCaseData("fun UByte.toInt(): Int = 1\nfun UByte.and(o: UByte): Int = 2\nfun UByte.shl(n: Int): Int = 3\nfun UInt.and(o: UInt): Int = 4\nfun UInt.toLong(): Int = 5\nfun UInt.compareTo(o: Int): Int = 6\nfun UInt.coerceAtMost(o: UInt): Int = 7\n\nfun f(a: Int): String { val b = (a + 200).toUByte(); val u = a.toUInt(); return \"${b.toInt()} ${b.and(3u.toUByte())} ${b.shl(1)} ${u.and(7u)} ${u.toLong()} ${u.compareTo(3)} ${u.coerceAtMost(0u)}\" }", "201 1 3 1 1 6 7").SetArgDisplayNames("member: of unsigned numbers"),
    new TestCaseData("fun List<Int>.map(g: (Int, Int) -> Int): Int = g(size, 5)\nfun List<Int>.filter(g: () -> Boolean): Int = 6\n\nfun f(a: Int): String = \"${listOf(a, 3).map { it + 1 }} ${listOf(a, 3).map { x, y -> x + y }} ${listOf(a, 3).filter { x -> x > 1 }}\"", "[2, 4] 7 [3]").SetArgDisplayNames("lambda: a lambda of another number of parameters"),
    new TestCaseData("fun List<Int>.map(g: (Int) -> Int): Int = g(size)\nclass P(val n: Int) { fun map(g: (Int) -> Int): Int = g(n) }\n\nfun f(a: Int): String { val g: (Int) -> Int = { it * 3 }; return \"${listOf(a, 3).map(g)} ${P(a).map(g)}\" }", "6 3").SetArgDisplayNames("lambda: a function value for the lambda"),
  ];

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [TestCaseSource(nameof(_snippets))]
  public void TheValue_IsKotlincs(string source, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [1])), Is.EqualTo(expected));

  [TestCaseSource(nameof(_snippets))]
  public void InCSharp_TheValueIsKotlincs(string source, string expected)
    => Assert.That(GeneratedCSharp.Compile(LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content, false).Method("f").Invoke(null, [1]), Is.EqualTo(expected));

  // Which functions kotlinc 2.4.21 on JDK 27 calls in place of an extension of the program with the same parameters.
  [TestCase("List<Int>", "listOf(1)", true, "get(Int = 1); contains(Int = 1); containsAll(List<Int> = listOf(1)); indexOf(Int = 1); lastIndexOf(Int = 1); isEmpty(); iterator(); listIterator(); listIterator(Int = 1); subList(Int = 1, Int = 1); forEach((Int) -> Unit = { }); stream(); parallelStream(); spliterator()")]
  [TestCase("List<Int>", "listOf(1)", false, "getFirst(); getLast(); reversed(); toArray(); first(); last(); size()")]
  [TestCase("MutableList<Int>", "mutableListOf(1)", true, "add(Int = 1); add(Int = 1, Int = 1); addAll(List<Int> = listOf(1)); addAll(Int = 1, List<Int> = listOf(1)); remove(Int = 1); removeAt(Int = 1); removeAll(List<Int> = listOf(1)); retainAll(List<Int> = listOf(1)); clear(); set(Int = 1, Int = 1); addFirst(Int = 1); addLast(Int = 1); removeFirst(); removeLast(); removeIf((Int) -> Boolean = { it > 0 }); replaceAll((Int) -> Int = { it })")]
  [TestCase("MutableList<Int>", "mutableListOf(1)", false, "sort(Comparator<Int> = compareBy<Int> { it }); reversed(); getFirst(); removeAll((Int) -> Boolean = { it > 0 }); retainAll((Int) -> Boolean = { it > 0 }); sort()")]
  [TestCase("List<Int>", "mutableListOf(1)", true, "removeFirst(); removeLast()")]
  [TestCase("List<Int>", "mutableListOf(1)", false, "sort(Comparator<Int> = compareBy<Int> { it })")]
  [TestCase("Set<Int>", "setOf(1)", true, "contains(Int = 1); containsAll(List<Int> = listOf(1)); isEmpty(); iterator(); forEach((Int) -> Unit = { }); stream()")]
  [TestCase("MutableSet<Int>", "mutableSetOf(1)", true, "add(Int = 1); addAll(List<Int> = listOf(1)); remove(Int = 1); removeAll(List<Int> = listOf(1)); retainAll(List<Int> = listOf(1)); clear(); removeIf((Int) -> Boolean = { it > 0 })")]
  [TestCase("Map<Int, Int>", "mapOf(1 to 1)", true, "get(Int = 1); containsKey(Int = 1); containsValue(Int = 1); isEmpty(); getOrDefault(Int = 1, Int = 1); forEach((Int, Int) -> Unit = { x, y -> })")]
  [TestCase("Map<Int, Int>", "mapOf(1 to 1)", false, "getOrElse(Int = 1, (Int) -> Int = { it })")]
  [TestCase("MutableMap<Int, Int>", "mutableMapOf(1 to 1)", true, "put(Int = 1, Int = 1); remove(Int = 1); remove(Int = 1, Int = 1); putAll(Map<Int, Int> = mapOf(1 to 1)); clear(); putIfAbsent(Int = 1, Int = 1); computeIfAbsent(Int = 1, (Int) -> Int = { it }); computeIfPresent(Int = 1, (Int, Int) -> Int = { x, y -> x + y }); compute(Int = 1, (Int, Int?) -> Int = { x, y -> x }); merge(Int = 1, Int = 1, (Int, Int) -> Int = { x, y -> x + y }); replace(Int = 1, Int = 1); replace(Int = 1, Int = 1, Int = 1); replaceAll((Int, Int) -> Int = { x, y -> x + y })")]
  [TestCase("MutableMap<Int, Int>", "mutableMapOf(1 to 1)", false, "getOrPut(Int = 1, (Int) -> Int = { it }); set(Int = 1, Int = 1)")]
  [TestCase("String", "\"abc\"", true, "get(Int = 1); subSequence(Int = 1, Int = 1); compareTo(String = \"a\"); plus(Int = 1); chars(); codePoints()")]
  [TestCase("String", "\"abc\"", false, "length(); isEmpty(); substring(Int = 1)")]
  [TestCase("Char", "'c'", true, "compareTo(Char = 'a'); plus(Int = 1); minus(Char = 'a'); minus(Int = 1); rangeTo(Char = 'a'); rangeUntil(Char = 'a'); inc(); dec(); toInt(); toByte(); toChar(); toLong(); toDouble()")]
  [TestCase("Char", "'c'", false, "isDigit()")]
  [TestCase("Boolean", "true", true, "not(); and(Boolean = true); or(Boolean = true); xor(Boolean = true); compareTo(Boolean = true)")]
  [TestCase("Int", "5", true, "compareTo(Int = 1); compareTo(Long = 1L); plus(Int = 1); rangeTo(Int = 1); rangeUntil(Int = 1); inc(); dec(); unaryMinus(); unaryPlus(); toByte(); toChar(); toDouble(); inv(); and(Int = 1); shl(Int = 1); ushr(Int = 1); rem(Int = 1)")]
  [TestCase("Int", "5", false, "plus(Char = 'a'); and(Long = 1L); mod(Int = 1); floorDiv(Int = 1); coerceIn(Int = 1, Int = 1); countOneBits(); rotateLeft(Int = 1); toUInt(); toString(Int = 1)")]
  [TestCase("Short", "5.toShort()", false, "inv(); and(Int = 1)")]
  [TestCase("Short", "5.toShort()", true, "plus(Int = 1); toInt(); toChar()")]
  [TestCase("UInt", "5u", true, "inv(); shl(Int = 1); toUByte(); toInt(); toDouble(); toByte(); shr(Int = 1); toULong()")]
  [TestCase("UInt", "5u", false, "ushr(Int = 1); plus(Int = 1)")]
  [TestCase("Double", "5.0", true, "toInt(); toByte(); toShort(); toChar(); plus(Int = 1); rem(Int = 1); inc(); toLong()")]
  [TestCase("Double", "5.0", false, "isNaN(); toBits(); rangeTo(Int = 1); mod(Int = 1)")]
  [TestCase("IntArray", "intArrayOf(1)", true, "get(Int = 1); set(Int = 1, Int = 1); iterator(); clone()")]
  [TestCase("IntArray", "intArrayOf(1)", false, "size(); contains(Int = 1); copyOf()")]
  [TestCase("Array<Int>", "arrayOf(1)", true, "get(Int = 1); set(Int = 1, Int = 1); iterator(); clone()")]
  public void AMemberOfTheLibrarysType_WinsOverAnExtension(string receiver, string value, bool member, string functions) => Assert.Multiple(() => {
    foreach (var function in functions.Split("; ")) {
      var (name, arguments) = (function[..function.IndexOf('(', StringComparison.Ordinal)], function[(function.IndexOf('(', StringComparison.Ordinal) + 1)..^1]);
      var given = arguments.Length == 0 ? [] : arguments.Split(", ").Aggregate(new System.Collections.Generic.List<string>(), (parts, part) => {
        // The commas of a type or a lambda part no arguments.
        if (parts.Count > 0 && !(parts[^1].Contains(" = ", StringComparison.Ordinal) && parts[^1].Count(character => character == '{') == parts[^1].Count(character => character == '}')))
          parts[^1] += ", " + part;
        else
          parts.Add(part);

        return parts;
      }).Select(part => part.Split(" = ")).ToList();
      var source = $"fun {receiver}.{name}({string.Join(", ", given.Select((part, index) => $"p{index}: {part[0]}"))}): Int = -77\n\nfun f(a: Int): String {{ val v = {value}; return \"${{v.{name}({string.Join(", ", given.Select(part => part[1]))})}}\" }}";
      var module = KotlinFrontend.Import("Snippet.kt", source).Module;
      var outcome = module is null ? null : PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [1]));
      // A member the subset lacks is refused; the extension is never called in its place.
      Assert.That(outcome, member ? Is.Not.EqualTo("-77") : Is.EqualTo("-77"), source);
    }
  });

  [TestCase("fun List<Int>.add(o: Int): Int = 1\n\nfun f(a: Int): String { val l = mutableListOf(a); return \"${l.add(2)}\" }", "'add', an extension the program declares for a List")]
  [TestCase("fun Map<Int, Int>.remove(o: Int): Int = 1\n\nfun f(a: Int): String = \"${mapOf(a to 1).remove(a)}\"", "'remove', an extension the program declares for a Map")]
  [TestCase("fun Int.plus(o: Int): Int = 1\n\nfun f(a: Int): String = \"${a.plus(2)}\"", "the member 'plus' of an Int")]
  [TestCase("data class D(val n: Int)\nfun D.toString(): String = \"no\"\n\nfun f(a: Int): String = D(a).toString()", "the class 'D' has no function 'toString'")]
  [TestCase("fun List<Int>.map(g: (Int) -> Int): Int = g(size)\n\nfun f(a: Int): String = \"${listOf(a).map { nothing }}\"", "the name 'nothing' is not declared")]
  [TestCase("class P(val n: Int) { fun map(g: (Int) -> Int): Int = g(n) }\n\nfun f(a: Int): String = \"${P(a).map(3) { it }}\"", "a function of the library with a lambda on a P")]
  [TestCase("class P(val n: Int) { fun map(g: (Int, Int) -> Int): Int = g(n, n) }\n\nfun f(a: Int): String = \"${P(a).map { it }}\"", "a function of the library with a lambda on a P")]
  [TestCase("class P(val n: Int) { fun map(k: Int): Int = k }\n\nfun f(a: Int): String = \"${P(a).map { it }}\"", "a function of the library with a lambda on a P")]
  [TestCase("class P(val n: Int) { fun fold(s: Int, g: (Int) -> Int): Int = g(s) }\n\nfun f(a: Int): String = \"${P(a).fold(z = 1) { it }}\"", "a function of the library with a lambda on a P")]
  [TestCase("fun List<Int>.map(g: (Int) -> Int): Int = g(size)\n\nfun f(a: Int): String = \"${nothing.map { it }}\"", "the name 'nothing' is not declared")]
  [TestCase("fun List<Int>.forEach(g: (Int) -> Unit) { g(0) }\n\nfun f(a: Int): String { var s = \"\"; val g: (Int) -> Unit = { s += it }; listOf(a).forEach(g); return s }", "the member 'forEach' of a List<Int>")]
  public void OutsideTheSubset_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }
}
