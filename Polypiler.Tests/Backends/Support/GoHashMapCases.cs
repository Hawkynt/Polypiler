using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Maps and sets of Kotlin whose loops show the order of the JVM's table (#4578), with what <c>kotlinc</c> 2.4.21 on the
/// JVM gives for each call. The fixture <c>JavaHashOrder.kt</c> holds the rest: many keys, collisions, capacities.
/// </summary>
internal static class GoHashMapCases {

  /// <summary>The functions.</summary>
  public const string Source = """
    package hashmaps

    fun small(a: Int): String {
        val b = HashMap<Byte, Int>()
        val s = HashMap<Short, Int>()
        for (i in 0..14) { b[(i * 37 + a).toByte()] = i; s[(i * 4099 + a).toShort()] = i }
        var text = ""
        for ((k, v) in b) text += "$k=$v,"
        text += "|"
        for ((k, v) in s) text += "$k=$v,"
        return text
    }

    fun texts(a: Int): String {
        val s = HashSet<String>()
        for (t in listOf("", "\uD83D\uDE00", "\u00E9", "\uD83D\uDE00\u00E9$a", "a", "b\uFFFD", "\uD834\uDD1E", "z$a")) s.add(t)
        var text = ""
        for (t in s) text += "$t,"
        return text
    }

    fun operations(a: Int): String {
        val m = HashMap<Int, Int>()
        for (i in 1..5) m[i * 16 + 1] = i
        var text = "" + (m[a] ?: -1) + m.containsKey(a) + m.getOrDefault(a, 7) + m.size
        m.remove(a)
        m[a + 16] = 9
        for ((k, v) in m) text += ",$k=$v"
        val s = HashSet<Int>()
        s.add(3)
        text += "," + s.add(a) + s.contains(a) + s.remove(a) + s.remove(a) + s.size
        for (k in s) text += ",$k"
        return text
    }

    fun full(a: Int): String {
        val m = HashMap<Int, Int>()
        for (i in 0 until a) m[i * 17] = i
        var text = ""
        for (k in m.keys) text += "$k,"
        return text
    }

    fun sized(a: Int): String {
        try {
            val m = HashMap<Int, Int>(a)
            for (k in listOf(64, 33, 1, 17, 8)) m[k] = k
            var text = ""
            for (k in m.keys) text += "$k,"
            m.clear()
            m[40] = 1
            m[8] = 2
            for (k in m.keys) text += "$k,"
            return text
        } catch (e: Exception) {
            return "refused"
        }
    }

    private fun grow(m: HashMap<Int, Int>, k: Int) {
        if (k > 2) m[k + 100] = k
    }

    fun changed(a: Int): String {
        val m = HashMap<Int, Int>()
        for (k in 1..4) m[k] = k
        var text = ""
        try {
            for (k in m.keys) {
                text += "$k,"
                m[k] = k + 1
                if (k == a) m.remove(k)
                if (k == a - 4) m.clear()
                if (a == 9) grow(m, k)
            }
        } catch (e: Exception) {
            text += "changed,"
        }
        for ((k, v) in m) text += "$k=$v,"
        return text
    }
    """;

  /// <summary>The calls, each with what the JVM gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Expected)> Outcomes { get; } = [
    (new("small", [0]), "0=0,-34=6,3=7,-68=12,37=1,-71=5,6=14,40=8,-105=11,74=2,-108=4,77=9,111=3,114=10,-31=13,|0=0,-24546=10,4099=1,-28645=9,8198=2,-32744=8,12297=3,16396=4,20495=5,24594=6,28693=7,-8150=14,-12249=13,-16348=12,-20447=11,"),
    (new("small", [1]), "-33=6,1=0,-67=12,4=7,-70=5,38=1,-104=11,7=14,41=8,-107=4,75=2,78=9,112=3,115=10,-30=13,|-24545=10,1=0,-28644=9,4100=1,-32743=8,8199=2,12298=3,16397=4,20496=5,24595=6,-8149=14,28694=7,-12248=13,-16347=12,-20446=11,"),
    (new("small", [-5]), "32=1,-2=7,1=14,35=8,-36=13,-5=0,69=2,-39=6,72=9,-73=12,106=3,-76=5,109=10,-110=11,-113=4,|-16353=12,8193=2,-20452=11,-5=0,12292=3,-24551=10,16391=4,-28650=9,20490=5,-32749=8,24589=6,28688=7,-8155=14,-12254=13,4094=1,"),
    (new("texts", [0]), ",a,\uD834\uDD1E,z0,\uD83D\uDE00\u00E90,\uD83D\uDE00,\u00E9,b\uFFFD,"),
    (new("texts", [7]), ",a,\uD834\uDD1E,\uD83D\uDE00,\u00E9,b\uFFFD,\uD83D\uDE00\u00E97,z7,"),
    (new("operations", [17]), "1true15,33=9,49=3,65=4,81=5,truetruetruefalse1,3"),
    (new("operations", [49]), "3true35,17=1,33=2,65=9,81=5,truetruetruefalse1,3"),
    (new("operations", [81]), "5true55,17=1,33=2,49=3,65=4,97=9,truetruetruefalse1,3"),
    (new("operations", [2]), "-1false75,17=1,33=2,49=3,65=4,81=5,18=9,truetruetruefalse1,3"),
    (new("full", [0]), ""),
    (new("full", [1]), "0,"),
    (new("full", [12]), "0,17,34,51,68,85,102,119,136,153,170,187,"),
    (new("full", [13]), "0,34,68,102,136,170,204,17,51,85,119,153,187,"),
    (new("full", [24]), "0,289,34,323,68,357,102,391,136,170,204,238,272,17,306,51,340,85,374,119,153,187,221,255,"),
    (new("full", [25]), "0,323,68,391,136,204,272,17,340,85,408,153,221,289,34,357,102,170,238,306,51,374,119,187,255,"),
    (new("sized", [-1]), "refused"),
    (new("sized", [0]), "64,8,33,1,17,40,8,"),
    (new("sized", [1]), "64,8,33,1,17,40,8,"),
    (new("sized", [2]), "64,8,33,1,17,40,8,"),
    (new("sized", [3]), "64,8,33,1,17,40,8,"),
    (new("sized", [16]), "64,33,1,17,8,40,8,"),
    (new("sized", [17]), "64,33,1,8,17,40,8,"),
    (new("sized", [64]), "64,1,8,17,33,8,40,"),
    (new("changed", [0]), "1,2,3,4,1=2,2=3,3=4,4=5,"),
    (new("changed", [1]), "1,changed,2=2,3=3,4=4,"),
    (new("changed", [2]), "1,2,changed,1=2,3=3,4=4,"),
    (new("changed", [3]), "1,2,3,changed,1=2,2=3,4=4,"),
    (new("changed", [5]), "1,changed,"),
    (new("changed", [6]), "1,2,changed,"),
    (new("changed", [9]), "1,2,3,changed,1=2,2=3,3=4,4=4,103=3,")
  ];

  /// <summary>The calls.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [.. Outcomes.Select(outcome => outcome.Call)];

}
