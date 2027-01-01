// vararg parameters and spread arguments (#2543): none, one and many arguments, a spread alone,
// mixed with values and two spreads, a parameter in front of and behind the vararg, named
// arguments after it, Long and Double elements, a spread that copies, and the order the
// arguments are evaluated in. Written for this repository.
package varargs

private fun sum(vararg values: Int): Int {
    var total = 0
    for (value in values) total += value
    return total
}

private fun scaled(factor: Long, vararg values: Long): Long {
    var total = 0L
    for (value in values) total += value * factor
    return total
}

private fun largest(vararg values: Double): Double {
    var best = Double.NEGATIVE_INFINITY
    for (value in values) if (value > best) best = value
    return best
}

private fun zeroFirst(vararg values: Int): Int {
    values[0] = 0
    return values.size
}

fun sums(a: Int): Int = sum() + sum(a) + sum(1, 2, a) * 10

fun spreads(a: Int): Int {
    val some = intArrayOf(a, 4)
    return sum(*some) + sum(1, *some, 10) * 100 + sum(*some, *IntArray(a and 3)) * 10000
}

fun longs(a: Int): Long = scaled(3L, a.toLong(), 2_000_000_000L) + scaled(a.toLong())

fun doubles(a: Int): Double = largest(1.5, a.toDouble(), -2.0)

fun copies(a: Int): Int {
    val values = intArrayOf(a, a)
    val size = zeroFirst(*values)
    return values[0] * 10 + size
}

private var log = 0L

private fun traced(x: Int): Int {
    log = log * 10 + x
    return x
}

private fun counted(vararg values: Int, extra: Int): Int = values.size * 100 + extra

fun order(a: Int): Long {
    log = 0L
    val result = counted(traced(1), *intArrayOf(traced(2)), traced(3), extra = traced(a and 7))
    return log * 1000 + result
}
