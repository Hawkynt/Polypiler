using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Maps and sets of Kotlin with nullable keys (#4894), with what <c>kotlinc</c> 2.4.21 on the JVM gives for each call:
/// every operation, <c>null</c> beside the zero of its type, keys of every kind, each order, a loop that inserts.
/// </summary>
internal static class GoOptionalKeyCases {

  /// <summary>The functions.</summary>
  public const string Source = """
    package nullkeys

    enum class E { X, Y, Z }
    data class D(val a: Int, val b: String?)
    class Plain(val a: Int)
    sealed interface Shape
    data class Circle(val r: Int) : Shape
    data object Dot : Shape
    class Held { val seen = HashMap<String?, Int>(); var names: MutableSet<Int?> = mutableSetOf() }

    fun absentIf(t: Boolean, s: String): String? = if (t) null else s
    fun numberIf(t: Boolean, x: Int): Int? = if (t) null else x

    fun find(a: Int): String {
        val m = mutableMapOf<String?, Int>("" to 1, null to 2)
        m[absentIf(a == 1, "x$a")] = 3
        return "${m.size} ${m[null]} ${m[""]} ${m["x0"]} ${null in m} ${m.containsKey(absentIf(a == 0, "y"))} ${m.getOrDefault(absentIf(a == 2, "z"), -1)}"
    }

    fun unwalked(a: Int): Int {
        val m = HashMap<Int?, Int>()
        for (i in 0..a) m[numberIf(i % 3 == 0, i % 4)] = i
        var n = m.size * 100 + (m[null] ?: -1)
        if (m.remove(numberIf(a % 2 == 0, 1)) != null) n += 1000
        if (null in m) n += 10000
        val v = m[null]
        if (v != null) n += v * 100000
        m.clear()
        return n + m.size
    }

    fun insertion(a: Int): String {
        val m = linkedMapOf<String?, Int>()
        m["b"] = 1
        m[null] = 2
        m["a"] = 3
        m[absentIf(a % 2 == 0, "b")] = 4
        var text = "$m"
        for ((k, v) in m) text += ";" + (if (k == null) "none" else k.length.toString()) + v
        text += " ${m.remove(null)} ${m.remove(null)} $m"
        m[null] = a
        return "$text $m"
    }

    fun table(a: Int): String {
        val m = HashMap<Int?, Int>()
        m[null] = -1
        for (i in 0..a * 9) m[i * 3] = i
        m.remove(null)
        m[null] = -2
        return "$m"
    }

    fun texts(a: Int): String {
        val s = HashSet<String?>()
        for (x in listOf("b", "Aa", "BB", "", "a$a")) s.add(x)
        val first = s.add(null)
        return "$first ${s.add(null)} ${s.size} $s"
    }

    fun kinds(a: Int): String {
        val longs = HashMap<Long?, Int>()
        longs[5000000000L * a] = 1
        longs[null] = 0
        longs[-1L] = 2
        val flags = HashMap<Boolean?, Int>()
        flags[true] = 1
        flags[numberIf(a == 0, a)?.let { it == 1 }] = 7
        val small = hashSetOf<Byte?>(3, null, (-a).toByte())
        val short = linkedSetOf<Short?>(null, a.toShort(), 1)
        val named = mutableSetOf<E?>(E.Y, null, E.X)
        return "$longs $flags $small $short $named ${E.Z in named} ${named.remove(null)} $named"
    }

    fun fields(a: Int): String {
        val h = Held()
        h.seen[null] = a
        h.seen["k"] = 1
        h.names.add(null)
        h.names.add(a)
        return "${h.seen} ${h.names} ${h.names.add(null)} ${h.names.contains(a)}"
    }

    fun objects(a: Int): String {
        val m = HashMap<D?, Int>()
        m[D(a, null)] = 1
        m[null] = 2
        m[D(1, null)] = 3
        return "${m.size} ${m[null]} ${m[D(a, null)]} ${null in m} $m"
    }

    fun classes(a: Int): String {
        val s = linkedSetOf<Shape?>()
        for (i in 0..a) { s.add(Circle(i % 2)); s.add(null); s.add(Dot) }
        val p = Plain(a)
        val m = mutableMapOf<Plain?, Int>(p to 1, null to 2, Plain(a) to 3)
        val q = linkedMapOf<Pair<Int?, String>?, Int>(Pair(null, "x") to 1, null to 2)
        val key: Pair<Int?, String>? = if (a == 0) null else Pair(if (a == 1) null else 0, "x")
        q[key] = 5
        var text = ""
        for ((k, v) in q) text += if (k == null) "none$v," else "${k.first}$v,"
        return "${s.size} ${Circle(1) in s} ${null in s} ${m.size} ${m[p]} ${m[null]} ${m[Plain(a)]} $text ${q.remove(null)} ${q.size}"
    }

    fun loops(a: Int): String {
        val s = linkedSetOf<Int?>(3, null, a, 4)
        var sum = 0
        val kept = ArrayList<Int>()
        for (x in s) {
            if (x == null) {
                sum += 1000
            } else {
                kept.add(x)
                sum += x!!
            }
        }
        val doubled = s.map { (it ?: 50) * 2 }
        return "$sum $kept $doubled ${s.any { it == null }} ${s == linkedSetOf<Int?>(null, 4, a, 3)}"
    }

    fun calls(a: Int): String {
        var n = 0
        fun next(): String? { n++; return absentIf(n % 2 == 0, "n$n") }
        val m = linkedMapOf<String?, String>()
        for (i in 0..a) m[next()] = next() ?: "none"
        val first = m.getOrPut(next()) { "put" }
        return "$n $first $m"
    }

    fun changed(a: Int): String {
        val m = HashMap<String?, Int>()
        m[null] = 1
        m["b"] = 2
        try {
            for (k in m.keys) if (a == 1) m["c$k"] = 3
        } catch (e: Exception) {
            return "changed ${m.size}"
        }
        return "$m"
    }
    """;

  /// <summary>The calls, each with what the JVM gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Expected)> Outcomes { get; } = [
    (new("find", [0]), "3 2 1 3 true true -1"),
    (new("find", [1]), "2 3 1 null true false -1"),
    (new("find", [2]), "3 2 1 null true false 2"),
    (new("find", [3]), "3 2 1 null true false -1"),
    (new("unwalked", [0]), "1100"),
    (new("unwalked", [1]), "11200"),
    (new("unwalked", [2]), "1300"),
    (new("unwalked", [3]), "311303"),
    (new("insertion", [0]), "{b=1, null=4, a=3};11;none4;13 4 null {b=1, a=3} {b=1, a=3, null=0}"),
    (new("insertion", [1]), "{b=4, null=2, a=3};14;none2;13 2 null {b=4, a=3} {b=4, a=3, null=1}"),
    (new("insertion", [2]), "{b=1, null=4, a=3};11;none4;13 4 null {b=1, a=3} {b=1, a=3, null=2}"),
    (new("insertion", [3]), "{b=4, null=2, a=3};14;none2;13 2 null {b=4, a=3} {b=4, a=3, null=3}"),
    (new("table", [0]), "{0=0, null=-2}"),
    (new("table", [1]), "{0=0, null=-2, 18=6, 3=1, 21=7, 6=2, 24=8, 9=3, 27=9, 12=4, 15=5}"),
    (new("table", [2]), "{0=0, null=-2, 33=11, 3=1, 36=12, 6=2, 39=13, 9=3, 42=14, 12=4, 45=15, 15=5, 48=16, 18=6, 51=17, 21=7, 54=18, 24=8, 27=9, 30=10}"),
    (new("table", [3]), "{0=0, null=-2, 66=22, 3=1, 69=23, 6=2, 72=24, 9=3, 75=25, 12=4, 78=26, 15=5, 81=27, 18=6, 21=7, 24=8, 27=9, 30=10, 33=11, 36=12, 39=13, 42=14, 45=15, 48=16, 51=17, 54=18, 57=19, 60=20, 63=21}"),
    (new("texts", [0]), "true false 6 [Aa, BB, , null, b, a0]"),
    (new("texts", [1]), "true false 6 [Aa, BB, , a1, null, b]"),
    (new("texts", [2]), "true false 6 [Aa, BB, , null, a2, b]"),
    (new("texts", [3]), "true false 6 [Aa, BB, , null, b, a3]"),
    (new("kinds", [0]), "{0=1, null=0, -1=2} {null=7, true=1} [null, 0, 3] [null, 0, 1] [Y, null, X] false true [Y, X]"),
    (new("kinds", [1]), "{null=0, -1=2, 5000000000=1} {true=7} [null, -1, 3] [null, 1] [Y, null, X] false true [Y, X]"),
    (new("kinds", [2]), "{null=0, -1=2, 10000000000=1} {false=7, true=1} [null, -2, 3] [null, 2, 1] [Y, null, X] false true [Y, X]"),
    (new("kinds", [3]), "{null=0, -1=2, 15000000000=1} {false=7, true=1} [null, -3, 3] [null, 3, 1] [Y, null, X] false true [Y, X]"),
    (new("fields", [0]), "{null=0, k=1} [null, 0] false true"),
    (new("fields", [1]), "{null=1, k=1} [null, 1] false true"),
    (new("fields", [2]), "{null=2, k=1} [null, 2] false true"),
    (new("fields", [3]), "{null=3, k=1} [null, 3] false true"),
    (new("objects", [0]), "3 2 1 true {D(a=0, b=null)=1, null=2, D(a=1, b=null)=3}"),
    (new("objects", [1]), "2 2 3 true {null=2, D(a=1, b=null)=3}"),
    (new("objects", [2]), "3 2 1 true {null=2, D(a=2, b=null)=1, D(a=1, b=null)=3}"),
    (new("objects", [3]), "3 2 1 true {null=2, D(a=3, b=null)=1, D(a=1, b=null)=3}"),
    (new("classes", [0]), "3 false true 3 1 2 null null1,none5, 5 1"),
    (new("classes", [1]), "4 true true 3 1 2 null null5,none2, 2 1"),
    (new("classes", [2]), "4 true true 3 1 2 null null1,none2,05, 2 2"),
    (new("classes", [3]), "4 true true 3 1 2 null null1,none2,05, 2 2"),
    (new("loops", [0]), "1007 [3, 0, 4] [6, 100, 0, 8] true true"),
    (new("loops", [1]), "1008 [3, 1, 4] [6, 100, 2, 8] true true"),
    (new("loops", [2]), "1009 [3, 2, 4] [6, 100, 4, 8] true true"),
    (new("loops", [3]), "1007 [3, 4] [6, 100, 8] true true"),
    (new("calls", [0]), "3 put {n1=none, n3=put}"),
    (new("calls", [1]), "5 put {n1=none, n3=none, n5=put}"),
    (new("calls", [2]), "7 put {n1=none, n3=none, n5=none, n7=put}"),
    (new("calls", [3]), "9 put {n1=none, n3=none, n5=none, n7=none, n9=put}"),
    (new("changed", [0]), "{null=1, b=2}"),
    (new("changed", [1]), "changed 3"),
    (new("changed", [2]), "{null=1, b=2}"),
    (new("changed", [3]), "{null=1, b=2}")
  ];

  /// <summary>The calls.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [.. Outcomes.Select(outcome => outcome.Call)];

}
