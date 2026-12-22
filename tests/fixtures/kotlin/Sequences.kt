// generateSequence chains fused into one loop (#2697): every step and end, the lazy order of the
// lambdas' effects, nullable seeds and next elements, the exceptions of first. The shapes of Deblock's
// edges and Snapshot's free file name. Written for this repository.
package sequences

class Tally {
    var calls = 0
    var log = ""

    fun note(tag: String, v: Int): Int {
        calls++
        log += "$tag$v "
        return v
    }
}

fun edges(x: Int, b: Int, w: Int, r: Int): String {
    val origin = x and 7
    val block = (b and 7) + 1
    val width = w and 63
    val reach = r and 3
    val across = generateSequence(origin + block) { it + block }.takeWhile { it < width }
        .filter { it - reach >= 0 && it + reach - 1 < width }.toList()
    return "<$across>"
}

fun freeName(t: Int): String {
    val stem = if (t and 4 == 0) "a" else "shot"
    val taken = (t and 3) + 2
    return "<" + generateSequence(2) { it + 1 }.map { "$stem ($it).png" }.first { it.length > stem.length + 7 || !it.contains("($taken)") } + ">"
}

fun countdown(x: Int): String = "<" + generateSequence(x % 8) { if (it > 0) it - 1 else null }.toList() + ">"

fun nullableSeed(y: Int): String {
    val x: Int? = if (y % 5 == 0) null else y
    return "<" + generateSequence(if (x == null) null else x % 16) { if (it < 5) it + 2 else null }.toList() + ">"
}

fun noSeed(a: Int): String {
    var n = a and 7
    val read = generateSequence { if (n > 0) n-- else null }.toList()
    return "<$read $n>"
}

fun firstNone(a: Int): String {
    var n = a and 7
    return "<" + generateSequence { if (n > 0) n-- else null }.firstOrNull() + " $n>"
}

fun lazyOrder(x: Int): String {
    val a = x and 15
    val t = Tally()
    val r = generateSequence(t.note("s", a)) { t.note("n", it + 1) }
        .map { t.note("m", it * 2) }
        .filterNot { t.note("f", it) % 3 == 0 }
        .takeWhile { t.note("w", it) < 20 }
        .toList()
    return "<$r ${t.calls} ${t.log}>"
}

fun firstMatch(x: Int): String {
    val a = (x and 1023) + 2
    val t = Tally()
    val r = generateSequence(1) { t.note("n", it * a) }.firstOrNull { it > 20 }
    val q = generateSequence(1) { t.note("n", it * a) }.takeWhile { it < 10 }.firstOrNull { it > 20 }
    return "<$r $q ${t.calls}>"
}

fun firstOf(x: Int): String = try {
    "<" + generateSequence(x % 64) { if (it > 0) it - 1 else null }.filter { it % 7 == 6 }.first() + ">"
} catch (e: NoSuchElementException) {
    "<${e.message}>"
}

fun firstWith(x: Int): String = try {
    "<" + generateSequence(x % 64) { if (it > 0) it - 1 else null }.first { it > 4 } + ">"
} catch (e: NoSuchElementException) {
    "<${e.message}>"
}

fun longs(a: Long): String = "<" + generateSequence(a) { it shl 1 }.takeWhile { it > 0L }.filter { it % 3L != 0L }.map { "$it" }.toList().size + ">"
