// The syntax MediaDroyd uses that the parser read no further than (#2684): a string nested in the
// template of a string, type arguments before a trailing lambda, labels on trailing lambdas, where
// clauses, return, break and continue as operands, and as at
// the start of a line. The shapes of MpvShader, LibraryQuery, GlStage, MpvHooks, Colouring,
// PlaybackEngine and AppFolder. Written for this repository.
package syntaxgaps

open class Shape(val sides: Int)

class Square(val edge: Int) : Shape(4) {
    val area: Int
        get() = edge * edge
}

private fun <T> make(g: () -> T): T = g()

private fun <T> twice(x: T, g: (T) -> T): T = g(g(x))

private fun <T> same(x: T): T where T : Comparable<T> = x

private fun <T> larger(x: T, y: T): T
    where T : Comparable<T>, T : Any {
    return if (x > y) x else y
}

fun nested(a: Int): String {
    val count: Int? = if (a % 3 == 0) null else a
    return "v${count?.let { "[$it]" } ?: ""};${"<${"${a % 7}"}>"}"
}

fun braces(a: Int): String = "${if (a > 0) "}" else "{"}${'"'}${"\"$a\""}"

fun raw(a: Int): String = """r${"n${a / 2}"}"""

fun typed(a: Int): Int = make<Int> { a + 1 } + make<List<Int>> { listOf(a, a) }.size + twice<Int>(a) { it / 2 }

fun nullableTyped(a: Int): Int = make<Int?> { if (a > 0) a else null } ?: -1

fun labels(a: Int): Int {
    var s = 0
    listOf(1, 2, a).forEach each@{
        if (it == 2) return@each
        s += it
    }
    return s + listOf(1, 2, a).fold(0) acc@{ x, y ->
        if (y == 2) return@acc x
        x + y
    }
}

fun loops(a: Int): Int {
    var t = 0
    outer@ for (i in 0 until a % 50) {
        for (k in 0 until a % 50) {
            if (k > i) continue@outer
            if (i == 7) break@outer
            t += 1
        }
    }
    return t
}

fun constrained(a: Int): Int = same(a) + larger(a, 3)

fun operands(a: Int): Int {
    val n: Int? = if (a > 0) a else null
    val k = if (a == 5) return 55 else 2
    return maxOf(n ?: return -1, k) + intArrayOf(7, 8)[if (a % 2 == 0) 0 else 1]
}

fun indexed(a: Int): Int {
    val n: Int? = if (a > 0) 1 else null
    return intArrayOf(7, 8)[n ?: return 5]
}

fun jumps(a: Int): Int {
    var s = 0
    for (i in 0 until a % 40) {
        val k = if (i == 9) break else i
        val m = if (k % 2 == 0) continue else k
        s += m
    }
    return s
}

fun thrown(a: Int): Int {
    val n: Int? = if (a > 0) a else null
    return try {
        maxOf(n ?: throw IllegalStateException("none"), 1)
    } catch (e: IllegalStateException) {
        -2
    }
}

fun casts(a: Int): Int {
    val shape: Shape = Square(a % 1000)
    val square = shape
        as Square
    return square.area + square.sides
}
