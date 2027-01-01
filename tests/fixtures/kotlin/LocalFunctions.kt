// The result types of expression bodies (#2542): Int, Long, Float, Double, Boolean and String
// results inferred, a chain of them declared after its use, a member and an override; and local
// functions reading the parameters and vals of their function, a var read when called, a default,
// recursion, and one calling another declared before it. Written for this repository.
package localfunctions

private fun pavg(a: Int, b: Int) = (a + b + 1) shr 1

private fun wide(a: Int) = a.toLong() * 3_000_000_000L

private fun lerp(a: Double, b: Double, t: Double) = a + (b - a) * t

private fun even(a: Int) = a % 2 == 0

private fun label(a: Int) = if (even(a)) "even $a" else "odd $a"

fun averages(a: Int, b: Int): Int = pavg(a, b) + pavg(b, 7)

fun widened(a: Int): Long = wide(a) + chain(a)

fun chain(a: Int) = second(a) + 1

private fun second(a: Int) = a.toLong() * 2

fun blended(a: Int): Double = lerp(1.0, a.toDouble(), 0.25)

fun labelled(a: Int): String = label(a)

open class Shape(val side: Int) {
    open fun area() = side * side

    fun twice() = area() * 2
}

class Strip(side: Int, private val length: Int) : Shape(side) {
    override fun area() = side * length
}

fun areas(a: Int): Int {
    val shapes = listOf(Shape(a), Strip(a, 3))
    return shapes.sumOf { it.area() } + shapes[1].twice()
}

fun scaled(a: Int, k: Int): Int {
    val offset = a * 10
    fun scale(x: Int) = x * k + offset
    fun twice(x: Int): Int {
        return scale(x) * 2
    }
    return scale(1) + twice(2)
}

fun counted(a: Int): Int {
    var n = a
    fun read() = n
    n += 5
    val first = read()
    n *= 2
    return first * 1000 + read()
}

fun defaults(a: Int): Int {
    fun step(x: Int, by: Int = 3) = x + by
    return step(a) * 100 + step(a, by = -1)
}

fun factorial(a: Int): Long {
    fun fact(n: Int): Long = if (n <= 1) 1L else n * fact(n - 1)
    return fact(a and 15)
}

fun sums(a: Int): Int {
    val k = 3
    fun sum(n: Int): Int = if (n <= 0) 0 else n * k + sum(n - 1)
    return sum(a and 31)
}
