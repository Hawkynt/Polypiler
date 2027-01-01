using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Maps and sets of Kotlin keyed by data classes, pairs and triples (#4665), with what <c>kotlinc</c> 2.4.21 on the
/// JVM gives for each call: every operation, the numbers whose bits tell them apart, absent values, keys in keys, a key
/// that is changed, types above the classes.
/// </summary>
internal static class GoValueKeyCases {

  /// <summary>The functions.</summary>
  public const string Source = """
    package valuekeys

    data class P(val a: Int, val b: Int)
    data class N(val name: String, val p: P)
    data class D(val x: Double, val y: Float?)
    data class L(val xs: List<Int>)
    data class Q(val a: Int?, val s: String?, val t: Boolean, val c: Char)
    data class R(val r: IntRange)
    data class M(var a: Int)
    data class Link(val v: Int, val next: Link?)
    class Plain(val a: Int)
    data class W(val p: Plain, val q: P?)
    sealed interface Shape
    data class Circle(val r: Int) : Shape
    data class Box(val w: Int, val h: Int) : Shape
    data object Dot : Shape
    open class Base(val t: Int)
    data class Derived(val k: Int) : Base(k)

    fun find(a: Int): String {
        val m = mutableMapOf(P(1, 2) to "a")
        m[P(3, 4)] = "b"
        m[P(a, 2)] = "c"
        var text = "${m.size} ${m[P(1, 2)]} ${m[P(3, 4)]} ${m[P(5, 6)]} ${P(1, a + 1) in m} ${m.getOrDefault(P(a, a), "none")}"
        for ((k, v) in m) text += ",${k.a}${k.b}$v"
        return text
    }

    fun nested(a: Int): String {
        val m = mutableMapOf(N("x", P(1, 1)) to 1, N("y", P(0, 2)) to 2, N("x", P(a, 1)) to 3)
        val s = linkedSetOf(Triple(1, "a", true), Triple(a, "a", true), Triple(2, "b", false))
        return "${m.size} ${m[N("x", P(1, 1))]} ${m[N("y", P(1, 2))]} ${s.size} ${Triple(2, "b", false) in s}"
    }

    fun numbers(a: Int): String {
        val s = linkedSetOf<D>()
        val zero = a * 0.0
        for (x in listOf(zero, -zero, zero / zero, Double.NaN, 1.5)) { s.add(D(x, null)); s.add(D(x, 0f)); s.add(D(x, -0f)); s.add(D(x, Float.NaN)) }
        return "${s.size} ${D(Double.NaN, Float.NaN) in s} ${D(-0.0, null) in s} ${D(2.0, null) in s}"
    }

    fun absent(a: Int): String {
        val s = linkedSetOf(Q(null, null, true, 'a'), Q(0, null, true, 'a'), Q(a, null, true, 'a'), Q(null, "", true, 'a'), Q(null, null, false, 'a'), Q(null, null, true, 'b'), Q(null, null, true, 'a'))
        return "${s.size} ${Q(a, null, true, 'a') in s} ${Q(null, "", true, 'a') in s} ${Q(a, "", true, 'a') in s}"
    }

    fun contents(a: Int): String {
        val l = linkedSetOf(L(listOf(1, 2)), L(listOf(1, a)), L(listOf(2)))
        val r = linkedSetOf(R(1..2), R(1..a), R(5..1), R(IntRange.EMPTY))
        return "${l.size} ${L(listOf(2)) in l} ${l.remove(L(listOf(1, 2)))} ${l.size} ${r.size} ${R(1..a) in r}"
    }

    fun changed(a: Int): String {
        val k = M(1)
        val m = mutableMapOf(k to 1)
        k.a = a
        return "${m[k]} ${m[M(1)]} ${m[M(a)]} ${m.size}"
    }

    fun restored(a: Int): String {
        val k = M(1)
        val m = mutableMapOf(k to 1)
        k.a = a
        m[M(1)] = 5
        k.a = 1
        return "${m[k]} ${m[M(1)]} ${m.size} ${m.remove(M(1))} ${m.remove(M(1))} ${m.size}"
    }

    fun lists(a: Int): String {
        val m = mutableMapOf<L, Int>()
        for (i in 0..5) m[L(listOf(i, a))] = i
        m.remove(L(listOf(2, a)))
        m.remove(L(listOf(5, a)))
        m.remove(L(listOf(0, a)))
        m[L(listOf(2, 2))] = 7
        var text = "${m.size}"
        for ((k, v) in m) text += ",${k.xs}$v"
        return text
    }

    fun linked(a: Int): String {
        val m = mutableMapOf(Link(1, Link(a, null)) to "x", Link(1, Link(2, null)) to "y", Link(1, null) to "z")
        return "${m.size} ${m[Link(1, Link(2, null))]} ${m[Link(1, null)]} ${m[Link(2, null)]}"
    }

    fun identity(a: Int): String {
        val p = Plain(a)
        val q = Plain(a)
        val s = linkedSetOf(W(p, null), W(q, null), W(p, P(0, 0)), W(p, null))
        return "${s.size} ${W(q, null) in s} ${W(Plain(a), null) in s} ${W(q, P(0, 0)) in s}"
    }

    fun shapes(a: Int): String {
        val m = linkedMapOf<Shape, Int>()
        m[Circle(1)] = 1
        m[Circle(a)] = 2
        m[Box(1, 1)] = 3
        m[Dot] = 4
        m[Dot] = 5
        var text = "${m.size} ${m[Circle(1)]} ${m[Box(1, 1)]} ${m[Box(1, a)]} ${m[Dot]} ${Circle(3) in m}"
        for ((k, v) in m) text += if (k is Circle) ",c${k.r}$v" else ",$v"
        return text
    }

    fun bases(a: Int): String {
        val b = Base(1)
        val s = linkedSetOf<Base>(Derived(1), Derived(a), b, Base(1), b)
        return "${s.size} ${Derived(a) in s} ${b in s} ${Base(1) in s}"
    }

    fun removed(a: Int): String {
        val s = linkedSetOf<P>()
        for (i in 0..9) s.add(P(i % 5, i % 2))
        s.remove(P(a, a % 2))
        s.remove(P(9, 9))
        s.add(P(a, a % 2))
        var text = "${s.size}:"
        for (p in s) text += "${p.a}${p.b},"
        s.clear()
        text += "${s.size}${s.add(P(1, 1))}${s.add(P(1, 1))}"
        for (p in s) text += ",${p.a}${p.b}"
        return text
    }

    private val memo = HashMap<Pair<Int, Int>, Long>()

    fun paths(a: Int, b: Int): Long {
        if (a == 0 || b == 0) return 1
        val key = a to b
        val known = memo[key]
        if (known != null) return known
        val made = paths(a - 1, b) + paths(a, b - 1)
        memo[key] = made
        return made
    }
    """;

  /// <summary>The calls, each with what the JVM gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Expected)> Outcomes { get; } = [
    (new("find", [0]), "3 a b null false none,12a,34b,02c"),
    (new("find", [1]), "2 c b null true none,12c,34b"),
    (new("find", [2]), "3 a b null false c,12a,34b,22c"),
    (new("find", [3]), "3 a b null false none,12a,34b,32c"),
    (new("nested", [0]), "3 1 null 3 true"),
    (new("nested", [1]), "2 3 null 2 true"),
    (new("nested", [2]), "3 1 null 3 true"),
    (new("nested", [3]), "3 1 null 3 true"),
    (new("numbers", [0]), "16 true true false"),
    (new("numbers", [1]), "16 true true false"),
    (new("numbers", [2]), "16 true true false"),
    (new("numbers", [3]), "16 true true false"),
    (new("absent", [0]), "5 true true false"),
    (new("absent", [1]), "6 true true false"),
    (new("absent", [2]), "6 true true false"),
    (new("absent", [3]), "6 true true false"),
    (new("contents", [0]), "3 true true 2 2 true"),
    (new("contents", [1]), "3 true true 2 3 true"),
    (new("contents", [2]), "2 true true 1 2 true"),
    (new("contents", [3]), "3 true true 2 3 true"),
    (new("changed", [0]), "null null null 1"),
    (new("changed", [1]), "1 1 1 1"),
    (new("changed", [2]), "null null null 1"),
    (new("changed", [3]), "null null null 1"),
    (new("restored", [0]), "1 1 2 1 5 0"),
    (new("restored", [1]), "5 5 1 5 null 0"),
    (new("restored", [2]), "1 1 2 1 5 0"),
    (new("restored", [3]), "1 1 2 1 5 0"),
    (new("lists", [0]), "4,[1, 0]1,[3, 0]3,[4, 0]4,[2, 2]7"),
    (new("lists", [1]), "4,[1, 1]1,[3, 1]3,[4, 1]4,[2, 2]7"),
    (new("lists", [2]), "4,[1, 2]1,[3, 2]3,[4, 2]4,[2, 2]7"),
    (new("lists", [3]), "4,[1, 3]1,[3, 3]3,[4, 3]4,[2, 2]7"),
    (new("linked", [0]), "3 y z null"),
    (new("linked", [1]), "3 y z null"),
    (new("linked", [2]), "2 y z null"),
    (new("linked", [3]), "3 y z null"),
    (new("identity", [0]), "3 true false false"),
    (new("identity", [1]), "3 true false false"),
    (new("identity", [2]), "3 true false false"),
    (new("identity", [3]), "3 true false false"),
    (new("shapes", [0]), "4 1 3 null 5 false,c11,c02,3,5"),
    (new("shapes", [1]), "3 2 3 3 5 false,c12,3,5"),
    (new("shapes", [2]), "4 1 3 null 5 false,c11,c22,3,5"),
    (new("shapes", [3]), "4 1 3 null 5 true,c11,c32,3,5"),
    (new("bases", [0]), "4 true true false"),
    (new("bases", [1]), "3 true true false"),
    (new("bases", [2]), "4 true true false"),
    (new("bases", [3]), "4 true true false"),
    (new("removed", [0]), "10:11,20,31,40,01,10,21,30,41,00,0truefalse,11"),
    (new("removed", [1]), "10:00,20,31,40,01,10,21,30,41,11,0truefalse,11"),
    (new("removed", [2]), "10:00,11,31,40,01,10,21,30,41,20,0truefalse,11"),
    (new("removed", [3]), "10:00,11,20,40,01,10,21,30,41,31,0truefalse,11"),
    (new("paths", [0, 5]), "1"),
    (new("paths", [16, 16]), "601080390")
  ];

  /// <summary>The calls.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [.. Outcomes.Select(outcome => outcome.Call)];

}
