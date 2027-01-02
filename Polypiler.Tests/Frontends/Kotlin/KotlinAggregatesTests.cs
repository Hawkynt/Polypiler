using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary><c>reduce</c> and <c>reduceOrNull</c>, <c>average</c>, and the sorted lists, extremes and searches of arrays (#4994). The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinAggregatesTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("reduce: a list", "\nfun f(a: Int): String = \"${listOf(5, a, 7).reduce { x, y -> x * 10 + y }}\"", [(1, "517"), (2, "527")]),
    ("reduce: one element", "\nfun f(a: Int): String = \"${listOf(a).reduce { x, y -> x * 10 + y }}\"", [(1, "1"), (2, "2")]),
    ("reduce: a set", "\nfun f(a: Int): String = \"${setOf(3, a, 4).reduce { x, y -> x * 10 + y }}\"", [(1, "314"), (2, "324")]),
    ("reduce: strings", "\nfun f(a: Int): String = \"${listOf(\"p\", \"q$a\", \"r\").reduce { x, y -> y + x }}\"", [(1, "rq1p"), (2, "rq2p")]),
    ("reduce: an array", "\nfun f(a: Int): String = \"${intArrayOf(5, a, 7).reduce { x, y -> x - y }}\"", [(1, "-3"), (2, "-4")]),
    ("reduce: a double array", "\nfun f(a: Int): String = \"${doubleArrayOf(0.5, a * 1.0, 7.0).reduce { x, y -> x / y }}\"", [(1, "0.07142857142857142"), (2, "0.03571428571428571")]),
    ("reduce: an array of strings", "\nfun f(a: Int): String = \"${arrayOf(\"p\", \"q$a\").reduce { x, y -> x + y }}\"", [(1, "pq1"), (2, "pq2")]),
    ("reduce: a long array", "\nfun f(a: Int): String = \"${longArrayOf(1L shl 40, 3L, a.toLong()).reduce { x, y -> x * y }}\"", [(1, "3298534883328"), (2, "6597069766656")]),
    ("reduce: a byte array", "\nfun f(a: Int): String = \"${byteArrayOf(3, 4).reduce { x, y -> (x * a + y).toByte() }}\"", [(1, "7"), (100, "48")]),
    ("reduce: an empty list", "fun t(n: Int, g: () -> String): String = try { g() } catch (e: UnsupportedOperationException) { \"U \" + e.message } catch (e: NoSuchElementException) { \"N\" }\nfun f(a: Int): String = t(a) { \"${(1 until a).map { it }.reduce { x, y -> x + y }}\" }", [(1, "U Empty collection can't be reduced."), (2, "1"), (4, "6")]),
    ("reduce: an empty array", "fun t(n: Int, g: () -> String): String = try { g() } catch (e: UnsupportedOperationException) { \"U \" + e.message } catch (e: NoSuchElementException) { \"N\" }\nfun f(a: Int): String = t(a) { \"${IntArray(a - 1) { it + 3 }.reduce { x, y -> x + y }}\" }", [(1, "U Empty array can't be reduced."), (2, "3"), (4, "12")]),
    ("reduce: a function of the file", "fun u(x: Int, y: Int): Int = x * y + 1\nfun f(a: Int): String = \"${listOf(a, 3, 4).reduce(::u)}\"", [(1, "17"), (2, "29")]),
    ("reduce: a function of the object", "data class E(val l: Int, val r: Int)\nobject B {\n  private fun union(a: E, b: E): E = E(minOf(a.l, b.l), maxOf(a.r, b.r))\n  fun all(xs: List<E>): E = xs.reduce(::union)\n}\nfun f(a: Int): String = \"${B.all(listOf(E(a, 2), E(1, a), E(0, 9 - a)))}\"", [(1, "E(l=0, r=8)"), (2, "E(l=0, r=7)")]),
    ("reduce: a data class", "data class E(val l: Int)\nfun f(a: Int): String = \"${listOf(E(a), E(5)).reduce { x, y -> if (x.l > y.l) x else E(x.l + y.l) }}\"", [(1, "E(l=6)"), (7, "E(l=7)")]),
    ("reduce: to a supertype", "open class A(val n: Int)\nclass B(n: Int) : A(n)\nfun f(a: Int): String { val xs: List<A> = listOf(B(a), B(2), B(3)); return \"${xs.reduce { x, y -> A(x.n * 10 + y.n) }.n}\" }", [(1, "123"), (2, "223")]),
    ("reduce: a wider accumulator", "open class A(val n: Int)\nclass B(n: Int) : A(n)\nfun f(a: Int): String { val r: A = listOf(B(a), B(2)).reduce<A, B> { x, y -> A(x.n * 10 + y.n) }; return \"${r.n}\" }", [(1, "12"), (2, "22")]),
    ("reduce: a function value", "fun r(g: (Int, Int) -> Int, xs: List<Int>): Int = xs.reduce(g)\nfun f(a: Int): String = \"${r({ x, y -> x * y - a }, listOf(4, 5, 6))}\"", [(1, "113"), (2, "106")]),
    ("reduce: effects in order", "var l = \"\"\nfun f(a: Int): String { l = \"\"; val r = listOf(a, 2, 3).reduce { x, y -> l += \"$x$y;\"; x + y }; return \"$r $l\" }", [(1, "6 12;33;"), (2, "7 22;43;")]),
    ("reduce: return out of the function", "fun g(a: Int): Int { val r = listOf(1, 2, 3).reduce { x, y -> if (y == a) return -1; x + y }; return r }\nfun f(a: Int): String = \"${g(a)}\"", [(1, "6"), (2, "-1")]),
    ("reduce: a safe call", "\nfun f(a: Int): String = \"${(if (a > 1) listOf(1, a) else null)?.reduce { x, y -> x + y }}\"", [(1, "null"), (2, "3")]),
    ("reduceOrNull: a list", "\nfun f(a: Int): String = \"${(1 until a).map { it }.reduceOrNull { x, y -> x + y }}\"", [(1, "null"), (2, "1"), (4, "6")]),
    ("reduceOrNull: an array", "\nfun f(a: Int): String = \"${IntArray(a - 1) { it + 3 }.reduceOrNull { x, y -> x * y }}\"", [(1, "null"), (2, "3"), (4, "60")]),
    ("reduceOrNull: a default", "\nfun f(a: Int): String = \"${(1 until a).map { it }.reduceOrNull { x, y -> x + y } ?: -1}\"", [(1, "-1"), (4, "6")]),
    ("average: an int array", "\nfun f(a: Int): String = \"${intArrayOf(1, a, 4).average()}\"", [(1, "2.0"), (2, "2.3333333333333335")]),
    ("average: a long array", "\nfun f(a: Int): String = \"${longArrayOf(Long.MAX_VALUE, Long.MAX_VALUE, a.toLong()).average()}\"", [(1, "6.148914691236517E18"), (2, "6.148914691236517E18")]),
    ("average: a float array", "\nfun f(a: Int): String = \"${floatArrayOf(0.1f, a * 0.3f, 2.5f).average()}\"", [(1, "0.966666671137015"), (2, "1.066666675110658")]),
    ("average: a double array", "\nfun f(a: Int): String = \"${doubleArrayOf(0.1, a * 0.3).average()}\"", [(1, "0.2"), (2, "0.35")]),
    ("average: a byte array", "\nfun f(a: Int): String = \"${byteArrayOf(127, 127, -3).average() + a}\"", [(1, "84.66666666666667"), (2, "85.66666666666667")]),
    ("average: a short array", "\nfun f(a: Int): String = \"${shortArrayOf(32767, 32767, 1).average() + a}\"", [(1, "21846.0"), (2, "21847.0")]),
    ("average: none", "\nfun f(a: Int): String = \"${IntArray(0).average().isNaN().toString() + a}\"", [(1, "true1"), (2, "true2")]),
    ("average: none of a list", "\nfun f(a: Int): String = \"${(1 until a).map { it }.average()}\"", [(1, "NaN"), (2, "1.0"), (4, "2.0")]),
    ("average: a list of ints", "\nfun f(a: Int): String = \"${listOf(1, a, 4).average()}\"", [(1, "2.0"), (2, "2.3333333333333335")]),
    ("average: large ints", "\nfun f(a: Int): String = \"${listOf(Int.MAX_VALUE, Int.MAX_VALUE, a).average()}\"", [(1, "1.431655765E9"), (2, "1.4316557653333333E9")]),
    ("average: a list of longs", "\nfun f(a: Int): String = \"${listOf(1L, a.toLong()).average()}\"", [(1, "1.0"), (2, "1.5")]),
    ("average: a list of floats", "\nfun f(a: Int): String = \"${listOf(0.1f, 0.2f, a * 1f).average()}\"", [(1, "0.43333333482344943"), (2, "0.7666666681567827")]),
    ("average: a list of doubles", "\nfun f(a: Int): String = \"${listOf(0.1, 0.2, a * 1.0).average()}\"", [(1, "0.43333333333333335"), (2, "0.7666666666666666")]),
    ("average: a set", "\nfun f(a: Int): String = \"${setOf(1, a, 9).average()}\"", [(1, "5.0"), (2, "4.0")]),
    ("average: as a float", "\nfun f(a: Int): String = \"${floatArrayOf(1f, 2f, a * 1f).average().toFloat()}\"", [(1, "1.3333334"), (2, "1.6666666")]),
    ("average: nan stays", "fun f(a: Int): String { val x = floatArrayOf(1f, Float.NaN).average().takeIf { !it.isNaN() } ?: 0.0; return \"${x + a}\" }", [(1, "1.0"), (2, "2.0")]),
    ("average: a mapped list", "\nfun f(a: Int): String = \"${listOf(\"a\", \"bcd\").map { it.length * a }.average()}\"", [(1, "2.0"), (2, "4.0")]),
    ("sorted: an int array", "\nfun f(a: Int): String = \"${intArrayOf(5, a, -7, 3).sorted()}\"", [(1, "[-7, 1, 3, 5]"), (2, "[-7, 2, 3, 5]")]),
    ("sorted: a long array", "\nfun f(a: Int): String = \"${longArrayOf(5L, a.toLong(), Long.MIN_VALUE).sorted()}\"", [(1, "[-9223372036854775808, 1, 5]"), (2, "[-9223372036854775808, 2, 5]")]),
    ("sorted: a double array", "\nfun f(a: Int): String = \"${doubleArrayOf(0.0, -0.0, Double.NaN, a * 1.0, -1.0).sorted()}\"", [(1, "[-1.0, -0.0, 0.0, 1.0, NaN]"), (2, "[-1.0, -0.0, 0.0, 2.0, NaN]")]),
    ("sorted: a float array", "\nfun f(a: Int): String = \"${floatArrayOf(0f, -0f, Float.NaN, a * 1f).sorted()}\"", [(1, "[-0.0, 0.0, 1.0, NaN]"), (2, "[-0.0, 0.0, 2.0, NaN]")]),
    ("sorted: strings", "\nfun f(a: Int): String = \"${arrayOf(\"b\", \"a$a\", \"Z\").sorted()}\"", [(1, "[Z, a1, b]"), (2, "[Z, a2, b]")]),
    ("sorted: a byte array", "\nfun f(a: Int): String = \"${byteArrayOf(5, -3, 4).sorted().map { it * a }}\"", [(1, "[-3, 4, 5]"), (2, "[-6, 8, 10]")]),
    ("sorted: none", "\nfun f(a: Int): String = \"${IntArray(a - 1).sorted()}\"", [(1, "[]"), (2, "[0]")]),
    ("sorted: descending", "\nfun f(a: Int): String = \"${intArrayOf(5, a, -7, 3).sortedDescending()}\"", [(1, "[5, 3, 1, -7]"), (2, "[5, 3, 2, -7]")]),
    ("sorted: descending doubles", "\nfun f(a: Int): String = \"${doubleArrayOf(0.0, -0.0, Double.NaN, a * 1.0).sortedDescending()}\"", [(1, "[NaN, 1.0, 0.0, -0.0]"), (2, "[NaN, 2.0, 0.0, -0.0]")]),
    ("sorted: the array keeps its order", "fun f(a: Int): String { val x = intArrayOf(3, a, 1); val s = x.sorted(); return \"$s ${x[0]} ${s[s.size / 2]}\" }", [(1, "[1, 1, 3] 3 1"), (2, "[1, 2, 3] 3 2")]),
    ("sorted: the middle of it", "fun m(n: LongArray): Long { val s = n.sorted(); return s[s.size / 2] }\nfun f(a: Int): String = \"${m(longArrayOf(9L, a.toLong(), 4L))}\"", [(1, "4"), (2, "4")]),
    ("indexOf: an int array", "\nfun f(a: Int): String = \"${intArrayOf(5, 6, 5).indexOf(a + 4)}\"", [(1, "0"), (2, "1"), (3, "-1")]),
    ("indexOf: the last", "\nfun f(a: Int): String = \"${intArrayOf(5, 6, 5).lastIndexOf(a + 4)}\"", [(1, "2"), (2, "1"), (3, "-1")]),
    ("indexOf: a long array", "\nfun f(a: Int): String = \"${longArrayOf(5L, 6L).indexOf(a + 4L)}\"", [(1, "0"), (2, "1"), (3, "-1")]),
    ("indexOf: strings", "\nfun f(a: Int): String = \"${arrayOf(\"p1\", \"p2\").indexOf(\"p$a\")}\"", [(1, "0"), (2, "1"), (3, "-1")]),
    ("indexOf: a byte array", "\nfun f(a: Int): String = \"${byteArrayOf(1, 2).indexOf(a.toByte())}\"", [(1, "0"), (2, "1"), (258, "1"), (3, "-1")]),
    ("indexOf: a char array", "\nfun f(a: Int): String = \"${charArrayOf('a', 'b').indexOf('a' + a)}\"", [(0, "0"), (1, "1"), (2, "-1")]),
    ("indexOf: a boolean array", "\nfun f(a: Int): String = \"${booleanArrayOf(true, false).indexOf(a > 1)}\"", [(1, "1"), (2, "0")]),
    ("indexOf: effects once", "var l = 0\nfun f(a: Int): String = \"${intArrayOf(5, 6, 5).also { l += 1 }.indexOf(a + 4).toString() + l}\"", [(1, "01")]),
    ("indexOf: an enum", "enum class K { P, Q }\nfun f(a: Int): String = \"${arrayOf(K.Q, K.P).indexOf(if (a > 1) K.P else K.Q)}\"", [(1, "0"), (2, "1")]),
    ("indexOf: a data class", "data class D(val n: Int)\nfun f(a: Int): String = \"${arrayOf(D(1), D(2)).indexOf(D(a))}\"", [(1, "0"), (2, "1"), (3, "-1")]),
    ("contains: a member", "val t = intArrayOf(5, 6)\nfun f(a: Int): String = \"${t.contains(a + 4)} ${(a + 4) in t}\"", [(1, "true true"), (2, "true true"), (3, "false false")]),
    ("max: an int array", "\nfun f(a: Int): String = \"${intArrayOf(5, a, 3).max()}\"", [(1, "5"), (9, "9")]),
    ("max: a double array", "\nfun f(a: Int): String = \"${doubleArrayOf(0.5, a * 1.0, 0.7).max()}\"", [(1, "1.0"), (2, "2.0")]),
    ("max: nan", "\nfun f(a: Int): String = \"${doubleArrayOf(0.5, Double.NaN, a * 1.0).max()}\"", [(1, "NaN")]),
    ("max: zeros", "\nfun f(a: Int): String = \"${floatArrayOf(0f, -0f).max().toString() + floatArrayOf(-0f, 0f).max()}\"", [(1, "0.00.0")]),
    ("max: none", "fun t(n: Int, g: () -> String): String = try { g() } catch (e: UnsupportedOperationException) { \"U \" + e.message } catch (e: NoSuchElementException) { \"N\" }\nfun f(a: Int): String = t(a) { \"${LongArray(a - 1).max()}\" }", [(1, "N"), (2, "0")]),
    ("min: an int array", "\nfun f(a: Int): String = \"${intArrayOf(5, a, 3).min()}\"", [(1, "1"), (9, "3")]),
    ("min: a double array", "\nfun f(a: Int): String = \"${doubleArrayOf(0.5, a * 1.0, 0.7).min()}\"", [(1, "0.5"), (2, "0.5")]),
    ("min: nan", "\nfun f(a: Int): String = \"${doubleArrayOf(0.5, Double.NaN, a * 1.0).min()}\"", [(1, "NaN")]),
    ("min: zeros", "\nfun f(a: Int): String = \"${floatArrayOf(0f, -0f).min().toString() + floatArrayOf(-0f, 0f).min()}\"", [(1, "-0.0-0.0")]),
    ("min: none", "fun t(n: Int, g: () -> String): String = try { g() } catch (e: UnsupportedOperationException) { \"U \" + e.message } catch (e: NoSuchElementException) { \"N\" }\nfun f(a: Int): String = t(a) { \"${LongArray(a - 1).min()}\" }", [(1, "N"), (2, "0")]),
    ("maxOrNull: an int array", "\nfun f(a: Int): String = \"${intArrayOf(5, a, 3).maxOrNull()}\"", [(1, "5"), (9, "9")]),
    ("maxOrNull: a double array", "\nfun f(a: Int): String = \"${doubleArrayOf(0.5, a * 1.0, 0.7).maxOrNull()}\"", [(1, "1.0"), (2, "2.0")]),
    ("maxOrNull: nan", "\nfun f(a: Int): String = \"${doubleArrayOf(0.5, Double.NaN, a * 1.0).maxOrNull()}\"", [(1, "NaN")]),
    ("maxOrNull: zeros", "\nfun f(a: Int): String = \"${floatArrayOf(0f, -0f).maxOrNull().toString() + floatArrayOf(-0f, 0f).maxOrNull()}\"", [(1, "0.00.0")]),
    ("maxOrNull: none", "fun t(n: Int, g: () -> String): String = try { g() } catch (e: UnsupportedOperationException) { \"U \" + e.message } catch (e: NoSuchElementException) { \"N\" }\nfun f(a: Int): String = t(a) { \"${LongArray(a - 1).maxOrNull()}\" }", [(1, "null"), (2, "0")]),
    ("minOrNull: an int array", "\nfun f(a: Int): String = \"${intArrayOf(5, a, 3).minOrNull()}\"", [(1, "1"), (9, "3")]),
    ("minOrNull: a double array", "\nfun f(a: Int): String = \"${doubleArrayOf(0.5, a * 1.0, 0.7).minOrNull()}\"", [(1, "0.5"), (2, "0.5")]),
    ("minOrNull: nan", "\nfun f(a: Int): String = \"${doubleArrayOf(0.5, Double.NaN, a * 1.0).minOrNull()}\"", [(1, "NaN")]),
    ("minOrNull: zeros", "\nfun f(a: Int): String = \"${floatArrayOf(0f, -0f).minOrNull().toString() + floatArrayOf(-0f, 0f).minOrNull()}\"", [(1, "-0.0-0.0")]),
    ("minOrNull: none", "fun t(n: Int, g: () -> String): String = try { g() } catch (e: UnsupportedOperationException) { \"U \" + e.message } catch (e: NoSuchElementException) { \"N\" }\nfun f(a: Int): String = t(a) { \"${LongArray(a - 1).minOrNull()}\" }", [(1, "null"), (2, "0")]),
    ("reduce: characters", "\nfun f(a: Int): String = \"${\"hel${a}lo\".reduce { x, y -> if (x > y) x else y }}\"", [(1, "o"), (2, "o")]),
    ("reduce: no character", "fun t(n: Int, g: () -> String): String = try { g() } catch (e: UnsupportedOperationException) { \"U \" + e.message } catch (e: NoSuchElementException) { \"N\" }\nfun f(a: Int): String = t(a) { \"${\"abc\".substring(a).reduce { x, y -> if (x > y) y else x }}\" }", [(1, "b"), (3, "U Empty char sequence can't be reduced.")]),
    ("reduce: a range", "\nfun f(a: Int): String = \"${(a..5).reduce { x, y -> x * y }}\"", [(1, "120"), (2, "120")]),
    ("reduce: an empty range", "fun t(n: Int, g: () -> String): String = try { g() } catch (e: UnsupportedOperationException) { \"U \" + e.message } catch (e: NoSuchElementException) { \"N\" }\nfun f(a: Int): String = t(a) { \"${(a..2).reduce { x, y -> x * y }}\" }", [(1, "2"), (3, "U Empty collection can't be reduced.")]),
    ("reduce: truth values", "\nfun f(a: Int): String = \"${listOf(true, a > 1, true).reduce { x, y -> x && y }}\"", [(1, "false"), (2, "true")]),
    ("reduce: lists", "\nfun f(a: Int): String = \"${listOf(listOf(a), listOf(2, 3)).reduce { x, y -> x + y }}\"", [(1, "[1, 2, 3]"), (2, "[2, 2, 3]")]),
    ("reduce: with its type", "\nfun f(a: Int): String = \"${listOf(a, 2).reduce<Int, Int> { x, y -> x - y }}\"", [(1, "-1"), (2, "0")]),
    ("reduceOrNull: strings", "\nfun f(a: Int): String = \"${(1 until a).map { \"$it\" }.reduceOrNull { x, y -> \"$x-$y\" }}\"", [(1, "null"), (2, "1"), (4, "1-2-3")]),
    ("reduce: in an expression", "\nfun f(a: Int): String = \"${1 + listOf(a, 2).reduce { x, y -> x * y } * 2}\"", [(1, "5"), (2, "9")]),
    ("sorted: characters", "\nfun f(a: Int): String = \"${charArrayOf('c', 'a' + a, 'B').sorted()}\"", [(1, "[B, b, c]"), (2, "[B, c, c]")]),
    ("sorted: entries", "enum class K { P, Q, R }\nfun f(a: Int): String = \"${arrayOf(K.R, K.entries[a], K.P).sorted()}\"", [(1, "[P, Q, R]"), (2, "[P, R, R]")]),
    ("max: characters", "\nfun f(a: Int): String = \"${charArrayOf('c', 'a' + a, 'B').max().toString() + charArrayOf('c', 'B').minOrNull()}\"", [(1, "cB"), (7, "hB")]),
    ("max: strings", "\nfun f(a: Int): String = \"${arrayOf(\"b\", \"a$a\", \"Z\").max() + arrayOf(\"b\", \"a$a\").minOrNull()}\"", [(1, "ba1"), (2, "ba2")]),
    ("max: bytes", "\nfun f(a: Int): String = \"${byteArrayOf(5, -3, 4).max() + shortArrayOf(5, -3).min() + a}\"", [(1, "3"), (2, "4")]),
    ("contains: strings", "\nfun f(a: Int): String = \"${arrayOf(\"p1\", \"p2\").contains(\"p$a\")}\"", [(1, "true"), (3, "false")]),
    ("contains: an effect of the array", "var l = 0\nfun t(): IntArray { l = 5; return intArrayOf(5, 7) }\nfun f(a: Int): String = \"${t().contains(l + a - 1)}\"", [(1, "true"), (2, "false")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void TheValueOfManyElements_IsKotlins(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  [TestCase("class A(val n: Int)\nfun f(a: Int): String = \"${listOf(a, 2).reduce { x, y -> A(x) }}\"", "reduce of Int elements to")]
  [TestCase("fun n(a: Int): Int? = if (a > 1) a else null\nfun f(a: Int): String = \"${listOf(n(a), n(2)).reduce { x, y -> y }}\"", "reduce of Int? elements is outside the imported subset")]
  [TestCase("fun f(a: Int): Int = listOf(a, 2).reduce(1) { x, y -> x + y }", "reduce")]
  [TestCase("fun f(a: Int): Int = doubleArrayOf(0.5).indexOf(0.5) + a", "the member 'indexOf' of a DoubleArray is outside the imported subset")]
  [TestCase("fun f(a: Int): Boolean = floatArrayOf(0.5f).contains(0.5f)", "the member 'contains' of a FloatArray is outside the imported subset")]
  [TestCase("fun f(a: Int): Double = booleanArrayOf(true).average()", "the member 'average' of a BooleanArray is outside the imported subset")]
  [TestCase("fun f(a: Int): Double = listOf(\"p\").average()", "the member 'average' of a List<String> is outside the imported subset")]
  [TestCase("class A(val n: Int)\nfun f(a: Int): Int = arrayOf(A(a)).sorted().size", "sorted of a List<A> is outside the imported subset")]
  [TestCase("fun u(x: UShort): Int = x.toInt()\nfun f(a: Int): String = \"${charArrayOf('a').sorted()}\"", "a list of Char beside a UShort")]
  [TestCase("fun u(x: UShort): Int = x.toInt()\nfun f(a: Int): Char = \"ab\".reduce { x, y -> y }", "reduce of Char beside a UShort")]
  [TestCase("fun f(a: Int): Int = intArrayOf(a).sorted { it }", "the member 'sorted' of an IntArray is outside the imported subset")]
  public void WhatTheSubsetLacks_IsRefusedByName(string source, string message)
    => Assert.That(() => KotlinOutcomes.Import(source), Throws.InvalidOperationException.With.Message.Contains(message));

  // kotlinc 2.4.21: one element never reaches the lambda, a second one does.
  [TestCase(1, "1")]
  [TestCase(2, "x")]
  public void ALambdaThatOnlyThrows_RunsForTheSecondElement(int argument, string expected) {
    var module = KotlinOutcomes.Import("fun f(a: Int): String = try { \"${listOf(1, 2).filter { it <= a }.reduce { _, _ -> throw IllegalStateException(\"x\") }}\" } catch (e: IllegalStateException) { \"${e.message}\" }");
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [argument])), Is.EqualTo(expected));
  }
}
