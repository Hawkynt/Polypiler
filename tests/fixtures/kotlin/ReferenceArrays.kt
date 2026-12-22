// Arrays of references (#2568): Array<T> of arrays, objects, enums and strings, made by arrayOf,
// emptyArray, arrayOfNulls and Array(n) { }, nested, read, written, shared and looped over; the
// shapes MediaDroyd's filters use (a table of directions, kernels of rows, a history of enum values,
// rows that are null until received). Written for this repository.
package referencearrays

enum class Field { UNDETERMINED, TOP, BOTTOM }

class Point(val x: Int, val y: Int)

private val DIRECTIONS = arrayOf(
    intArrayOf(-1, 0, 1, 0),
    intArrayOf(0, -1, 0, 1),
    intArrayOf(-1, -1, 1, 1),
)

private val NAMES: Array<String> = arrayOf("none", "top", "bottom")

fun direction(a: Int): Int {
    val row = DIRECTIONS[(a and 0x7fffffff) % DIRECTIONS.size]
    var s = 0
    for (v in row) s = s * 3 + v
    return s + DIRECTIONS.size
}

fun kernel(a: Int): Int {
    val n = (a and 3) + 2
    val m = Array(n) { i -> IntArray(n) { j -> (i + 1) * (j + 2) + a % 5 } }
    var trace = 0
    for (i in m.indices) trace += m[i][i]
    return trace + m.size * 100 + m[n - 1].size
}

fun edges(a: Int): Float {
    val b = (a and 15).toFloat()
    val edge = Array(2) { i -> Array(2) { j -> FloatArray(3) { k -> i * 4f + j * 2f + k + b } } }
    return edge[1][0][2] - edge[0][1][1] + edge[1][1][0] / 2f
}

fun history(a: Int): Int {
    val h = Array(4) { Field.UNDETERMINED }
    var x = a
    for (i in h.indices) {
        h[i] = if (x and 1 == 0) Field.TOP else Field.BOTTOM
        x = x shr 1
    }
    h[0] = Field.UNDETERMINED
    var s = 0
    for (f in h) s = s * 3 + f.ordinal
    return s
}

fun points(a: Int): Int {
    val n = a and 7
    val ps = Array(n) { Point(it, it * a) }
    val more = arrayOf(Point(1, 2), Point(3, 4))
    var s = 0
    for (p in ps) s += p.x + (p.y and 0xff)
    return s + more[1].x * more[0].y + ps.size
}

fun rows(a: Int): Int {
    val r = arrayOfNulls<IntArray>(4)
    val k = a and 3
    r[k] = intArrayOf(k, k * 2, 7)
    var s = 0
    for (row in r) s = s * 10 + (row?.size ?: 0)
    val first = r[0]
    return s + (if (first == null) -1 else first[2])
}

fun names(a: Int): String {
    val t = Array(3) { "#" + it + ":" + NAMES[(it + (a and 0xff)) % NAMES.size] }
    val e = emptyArray<String>()
    return t[0] + t[2] + e.size
}

fun shared(a: Int): Int {
    val base = intArrayOf(a and 0xff, 1)
    val m: Array<IntArray> = Array(3) { base }
    m[2][1] = 9
    val n: Array<Point?> = arrayOfNulls(2)
    n[1] = Point(a and 0xf, 5)
    return base[1] * 1000 + m[0][0] + (n[0]?.x ?: 50) + (n[1]?.x ?: 0)
}

// Array properties of a class without a declared type (#2578): sized by the companion's constants
// and filled by the class's own methods, which are declared after the fields.
class Meter(private val channels: Int) {
    private val history = Array(HISTORY) { Field.UNDETERMINED }
    private val weights = DoubleArray(channels) { weightOf(it) }
    private val rows = arrayOfNulls<IntArray>(ROWS)
    private val grid = Array(channels) { IntArray(ROWS) { it * channels } }

    private fun weightOf(channel: Int): Double = if (channel < 3) 1.0 else 1.41

    fun score(): Int {
        history[1] = Field.BOTTOM
        rows[channels % ROWS] = intArrayOf(channels)
        var s = 0
        for (f in history) s = s * 3 + f.ordinal
        for (w in weights) s += (w * 100).toInt()
        for (r in rows) s += r?.size ?: 0
        return s + grid[channels - 1][ROWS - 1]
    }

    companion object {
        private const val HISTORY = 4
        const val ROWS = 3
    }
}

fun meter(a: Int): Int = Meter((a and 7) + 1).score()
