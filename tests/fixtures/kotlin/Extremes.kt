// maxOf and minOf of three and more numbers (#2694): Int, Long, Byte, Short, UInt, Float and Double,
// integer literals typed by the other arguments, NaN and the zeros in every position, and arguments
// evaluated once in their order. The shapes of Deinterlacer's yadif and Greedy. Written for this
// repository.
package extremes

private fun show(v: Double): String = if (v.isNaN()) "NaN" else "" + v.toRawBits()

private fun show(v: Float): String = if (v.isNaN()) "NaN" else "" + v.toRawBits()

fun max3(a: Int, b: Int, c: Int): Int = maxOf(a, b, c)

fun min3(a: Int, b: Int, c: Int): Int = minOf(a, b, c)

fun yadif(d: Int, e: Int, c: Int): Int {
    val b = d xor 5
    val f = e + 3
    val max = maxOf(d - e, d - c, minOf(b - c, f - e))
    val min = minOf(d - e, d - c, maxOf(b - c, f - e))
    return maxOf(0, min, -max)
}

// The bounds of Greedy's clipping, held as a class holds them.
private class Bounds(val low: Int, val high: Int) {
    fun clip(v: Int): Int = maxOf(low, minOf(v, high, 255), 0)
}

fun greedy(l1: Int, l3: Int): Int {
    val max = minOf(maxOf(l1, l3) + 15, 255)
    val min = maxOf(minOf(l1, l3) - 15, 0)
    return max * 1000 + Bounds(min, max).clip(l1 xor l3)
}

fun longs(a: Long, b: Long): Long = maxOf(a, b, 3L, -a)

fun literals(a: Long): Long = minOf(1L, a, 3) + maxOf(a, 2, 4)

fun many(a: Int, b: Int): Int = maxOf(a, b, a xor b, a - b, 7) - minOf(a, b, a or b, 7, a + b)

fun bytes(a: Byte, b: Byte): Byte = maxOf(a, b, 0)

fun shorts(a: Short, b: Short): Short = minOf(a, b, 100)

fun unsigned(a: UInt, b: UInt): UInt = maxOf(a, b, 7u) - minOf(a, b, 7u)

fun doubles(a: Double, b: Double): String = show(maxOf(a, b, 0.0)) + "," + show(minOf(a, -0.0, b)) + "," + show(maxOf(-0.0, a, b, 0.0))

fun floats(a: Float, b: Float): String = show(maxOf(a, b, 1.5f)) + "," + show(minOf(-a, b, a))

fun ordered(a: Int): String {
    val log = mutableListOf<Int>()
    fun seen(x: Int): Int {
        log.add(x)
        return x
    }
    val top = maxOf(seen(a), seen(a + 1), seen(a - 1), seen(2))
    return "" + top + log
}
