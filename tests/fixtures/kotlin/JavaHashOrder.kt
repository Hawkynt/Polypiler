// HashMap and HashSet in the JVM's order (#2777), which the translation keeps: many keys, resizes,
// removals, collisions, a clear, the resizes a long bucket makes (never a tree bin, which the
// translation traps on), the initial capacities, sets and the keys of the other types. Written for
// this repository.
package javahashorder

private fun ints(m: HashMap<Int, Int>): String {
    var text = ""
    for (k in m.keys) text += "$k,"
    return text
}

private fun strings(m: HashMap<String, Int>): String {
    var text = ""
    for (k in m.keys) text += "$k,"
    return text
}

fun manyStrings(a: Int): String {
    val m = HashMap<String, Int>()
    var text = ""
    for (i in 0 until 100) {
        m["k${i + a}"] = i
        if (i == 4 || i == 12 || i == 13 || i == 24 || i == 49 || i == 99) text += strings(m) + "|"
    }
    return text
}

fun numbers(a: Int): String {
    val m = HashMap<Int, Int>()
    for (k in listOf(0, 16, 32, 48, 1, 17, 64, -1, -16, Int.MIN_VALUE, Int.MAX_VALUE, 1000000, a, a * 31, 65536, 65537, -65536)) m[k] = 1
    return ints(m)
}

fun removals(a: Int): String {
    val m = HashMap<Int, Int>()
    for (k in 0..20) m[k * (a + 2)] = k
    for (k in 0..20 step 2) m.remove(k * (a + 2))
    m[2 * (a + 2)] = 0
    m[4 * (a + 2)] = 0
    m[a + 2] = 99
    for (k in 100..110) m[k] = k
    var values = ""
    for (v in m.values) values += "$v,"
    return ints(m) + "|" + values
}

fun cleared(a: Int): String {
    val m = HashMap<Int, Int>()
    for (k in 0..40) m[k + a] = k
    m.clear()
    m[17] = 1
    m[1] = 2
    m[33] = 3
    return ints(m)
}

fun collisions(a: Int): String {
    val m = HashMap<Int, Int>()
    var text = ""
    for (i in 0..7) {
        m[i * 16 * (a + 2)] = i
        m[i * 16 * (a + 2) + 3] = i
    }
    text += ints(m) + "|"
    m[8 * 16 * (a + 2)] = 8
    text += ints(m) + "|"
    m[9 * 16 * (a + 2) + 1] = 9
    return text + ints(m)
}

fun longBucket(a: Int): String {
    val m = HashMap<Int, Int>()
    var text = ""
    for (i in 0..8) {
        m[i * 128 * (a + 2)] = i
        m[i + 1] = i
        text += ints(m) + "|"
    }
    m.remove(5 * 128 * (a + 2))
    m.remove(0)
    return text + ints(m)
}

fun sameHash(a: Int): String {
    val m = HashMap<String, Int>()
    val parts = listOf("Aa", "BB")
    var text = ""
    for (x in parts) for (y in parts) for (z in parts) {
        m[x + y + z + a] = 1
        text += strings(m) + "|"
    }
    return text
}

fun others(a: Int): String {
    val longs = HashMap<Long, Int>()
    for (k in listOf(0L, 1L, -1L, 4294967296L, -4294967296L, 4294967297L, Long.MAX_VALUE, Long.MIN_VALUE, a.toLong() shl 33)) longs[k] = 1
    var text = ""
    for (k in longs.keys) text += "$k,"
    val bools = HashMap<Boolean, Int>()
    bools[true] = 1
    bools[false] = 0
    text += "|"
    for (k in bools.keys) text += "$k,"
    return text
}

fun sets(a: Int): String {
    val s = HashSet<String>()
    for (i in 0..30) s.add("s" + (i * 7 + a))
    for (i in 0..30 step 3) s.remove("s" + (i * 7 + a))
    s.add("s0")
    val t = hashSetOf("b", "a", "c", "$a")
    val u = hashSetOf<Int>()
    for (i in 20 downTo 0) u.add(i * 5 + a)
    var text = ""
    for (e in s) text += "$e,"
    text += "|"
    for (e in t) text += "$e,"
    text += "|"
    for (e in u) text += "$e,"
    return text
}

fun capacities(a: Int): String {
    val small = hashMapOf(17 to 0, 1 to 0, 33 + a to 0)
    val sized = HashMap<Int, Int>(100)
    for (k in listOf(1, 65, 129, 17, 33 + a)) sized[k] = 0
    val zero = HashMap<Int, Int>(0)
    for (k in listOf(3, 1, 2, 5 + a)) zero[k] = 0
    val many = hashMapOf(1 to 0, 2 to 0, 3 to 0, 4 to 0, 17 to 0, 18 to 0, 33 + a to 0)
    val empty = hashMapOf<Int, Int>()
    empty[17] = 0
    empty[1] = 0
    return ints(small) + "|" + ints(sized) + "|" + ints(zero) + "|" + ints(many) + "|" + ints(empty)
}

fun updates(a: Int): String {
    val m = HashMap<String, Int>()
    for (k in listOf("x", "y", "z", "w$a")) m[k] = 1
    m["x"] = 2
    m.put("y", 3)
    m.remove("z")
    m["z"] = 6
    var text = ""
    for ((k, v) in m) text += "$k=$v,"
    return text
}

data class Spot(val x: Int, val label: String, val wide: Long)

// Keys of a pair and of a data class of an Int, a String and a Long (#2817): the Java hash 31 * h + hash(property).
fun valueKeys(a: Int): String {
    val pairs = HashSet<Pair<Int, Int>>()
    for (i in 0 until 20) pairs.add((a + i % 7) to (i * a % 5))
    val spots = HashMap<Spot, Int>()
    for (i in 0 until 14) spots[Spot(i - a, "s${i % 4}", a.toLong() * 1000003L + i)] = i
    var text = ""
    for (p in pairs) text += "${p.first}:${p.second},"
    text += "|"
    for (s in spots.keys) text += "${s.x}${s.label}=${spots[s]},"
    return text
}

data class Mark(val at: Double, val scale: Float?, val tag: Char, val note: String?)

// Keys of a data class of a Double, a nullable Float, a Char and a nullable String (#2817): the canonical bits of the numbers, -0.0 apart from 0.0.
fun floatKeys(a: Int): String {
    val marks = HashMap<Mark, Int>()
    for (i in 0 until 15) marks[Mark((i - 7) * 0.5 + a, if (i % 4 == 0) null else i * 0.125f, 'a' + i % 4, if (i % 3 == 0) null else "n$a")] = i
    marks[Mark(-0.0, null, 'a', null)] = 90
    marks[Mark(0.0, null, 'a', null)] = 91
    var text = ""
    for (m in marks.keys) text += "${marks[m]},"
    return text
}
