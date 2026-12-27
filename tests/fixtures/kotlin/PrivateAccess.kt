// Private members used by nested classes and local functions (#2717): Deinterlacer's local function
// calling a private function of its object, MotionInterpolation's nested Estimator calling one of the
// object around it, and a nested class reading the private fields of its outer class. The C# compiles
// only where these stay reachable. Written for this repository.
package privateaccess

object Filters {
    private fun pavg(a: Int, b: Int): Int = (a + b + 1) shr 1

    fun smooth(n: Int): Int {
        fun pair(x: Int, y: Int): Int = pavg(x, y) + pavg(y, x + 1)
        return pair(n, n * 3) - pair(n - 1, 2)
    }

    class Estimator(private val bias: Int) {
        fun estimate(a: Int, b: Int, c: Int): Int = midPred(a, b, c) + bias
    }

    private fun midPred(a: Int, b: Int, c: Int): Int = maxOf(minOf(a, b), minOf(maxOf(a, b), c))
}

class Source(private val start: Int) {
    private var served = 0

    private fun step(): Int = start + served * 2

    fun next(): Int {
        fun take(): Int {
            val v = step()
            served++
            return v
        }
        return take()
    }

    class Probe {
        fun peek(s: Source): Int = s.served * 10 + s.start
    }
}

fun filters(n: Int): String {
    val e = Filters.Estimator(n and 7)
    return "<" + Filters.smooth(n and 1023) + " " + e.estimate(n, n shr 2, -n) + ">"
}

fun sources(n: Int): String {
    val s = Source(n and 255)
    val first = s.next()
    val second = s.next()
    return "<" + first + " " + second + " " + Source.Probe().peek(s) + ">"
}
