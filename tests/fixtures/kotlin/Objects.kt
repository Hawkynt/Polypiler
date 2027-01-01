// Objects and the functions of kotlin.math (#2337): an object of constants, a table, state and
// functions, an object nested in it, the object named as the file, which is the module itself, and
// the functions of kotlin.math on Float and Double with the members roundToInt, roundToLong, pow and
// the coercions. A function with a tolerance is rounded to nine digits, so that the bits of the JVM's
// and .NET's implementations, which may differ in the last place, do not decide the result. Written
// for this repository.
package objects

import kotlin.math.E
import kotlin.math.PI
import kotlin.math.cbrt
import kotlin.math.cos
import kotlin.math.exp
import kotlin.math.hypot
import kotlin.math.ln
import kotlin.math.log10
import kotlin.math.log2
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.roundToInt
import kotlin.math.roundToLong
import kotlin.math.sin
import kotlin.math.tanh

object Limits {
    const val MIN = 32L * 1024
    const val MAX: Long = 2000L * 64
    val table = intArrayOf(1, 2, 3, 5, 8)
    var calls = 0
    private const val SCALE = 4

    fun clamp(x: Long): Long = (x / SCALE).coerceIn(MIN, MAX)

    fun clamp(x: Int): Int = x.coerceIn(0, 100)

    fun pick(i: Int): Int {
        calls++
        return table[(i and 0x7fffffff) % table.size] + twice(calls)
    }

    private fun twice(x: Int): Int = x * 2

    object Inner {
        const val K = 7

        fun k(x: Int): Int = x * K + Limits.MIN.toInt()
    }
}

object Objects {
    const val BASE = 10

    fun scaled(x: Int): Int = x * BASE + Limits.Inner.K
}

fun clampLong(x: Long): Long = Limits.clamp(x)

fun clampInt(x: Int): Int = Limits.clamp(x)

fun picked(a: Int, b: Int): Int {
    Limits.calls = 0
    val first = Limits.pick(a)
    return first * 100 + Limits.pick(b) + Limits.calls
}

fun inner(x: Int): Int = Limits.Inner.k(x) + Objects.scaled(x)

fun moduleObject(x: Int): Int = Objects.scaled(x) - Objects.BASE

private fun nine(x: Double): Long = (x * 1e9).roundToLong()

fun powF(x: Float, y: Float): Float = x.pow(y)

fun powD(x: Double, y: Double): Long = nine(x.pow(y))

fun powInt(x: Double, n: Int): Long = nine(x.pow(n))

fun expD(x: Double): Long = nine(exp(x))

fun lnF(x: Float): Long = nine(ln(x).toDouble())

fun log10D(x: Double): Long = nine(log10(x))

fun log2D(x: Double): Long = nine(log2(x))

fun trig(x: Double): Long = nine(sin(x) + cos(x))

fun tanhF(x: Float): Long = nine(tanh(x).toDouble())

fun cbrtD(x: Double): Long = nine(cbrt(x))

fun hypotD(a: Double, b: Double): Long = nine(hypot(a, b))

fun minMax(a: Double, b: Double): Double = min(a, b) - max(a, b)

fun minMaxF(a: Float, b: Float): Float = max(a, b) + min(a, b)

fun minLong(a: Long, b: Long): Long = min(a, b)

fun maxInt(a: Int, b: Int): Int = max(a, b)

fun roundD(x: Double): Int = x.roundToInt()

fun roundF(x: Float): Int = x.roundToInt()

fun roundL(x: Double): Long = x.roundToLong()

fun roundLF(x: Float): Long = x.roundToLong()

fun coerceD(x: Double, a: Double, b: Double): Double = x.coerceIn(a, b)

fun coerceF(x: Float): Float = x.coerceIn(-1f, 1f)

fun coerceInt(x: Int, a: Int, b: Int): Int = x.coerceIn(a, b)

fun atLeast(x: Double): Double = x.coerceAtLeast(0.0)

fun atMost(x: Float): Float = x.coerceAtMost(2.5f)

fun atLeastInt(x: Int): Int = x.coerceAtLeast(-5)

fun circle(r: Double): Long = nine(PI * r * r + E)
