// Local functions of members and branching array initializers (#2709): MotionInterpolation's block
// search, whose local cost function returns early, calls a private method and assigns the variables
// of the method around it; one local function calling another; one returning from inside an inlined
// lambda; and its blending, an IntArray initializer ending with an if whose branches hold statements.
// Written for this repository.
package memberlocals

class Search(private val limit: Int) {
    private val diamond = intArrayOf(-1, 1, -2, 2)

    private fun penalty(x: Int): Int = (x and 3) * 2

    fun best(seed: Int): Int {
        var costMin = Int.MAX_VALUE
        var at = -1
        fun cost(x: Int) {
            if (x < 0 || x > limit) return
            val c = penalty(x) + (x - seed) * (x - seed)
            if (c < costMin) {
                costMin = c
                at = x
            }
        }
        cost(seed)
        do {
            val start = at
            for (d in diamond) cost(start + d)
        } while (start != at)
        return at * 1000 + minOf(costMin, 999)
    }

    fun scaled(a: Int): Int {
        fun double(v: Int): Int = v * 2 + limit
        fun quad(v: Int): Int {
            return double(double(v))
        }
        return quad(a)
    }

    fun firstSquare(a: Int): Int {
        fun find(bound: Int): Int {
            (0..limit).forEach { if (it * it > bound) return it }
            return -1
        }
        return find(a)
    }
}

class Blend(private val alpha: Int) {
    fun mix(seed: Int): String {
        val weights = IntArray(6) { (it + seed) and 3 }
        val out = IntArray(6) { k ->
            if (weights[k] == 0) {
                val v = (16 - alpha) * k + alpha * (k + 1)
                (v + 8) / 16
            } else {
                k * weights[k]
            }
        }
        val labels = Array(3) { i ->
            when (i) {
                0 -> {
                    val t = "a" + alpha
                    t + t
                }
                else -> "b" + (i + seed)
            }
        }
        return "" + out.toList() + " " + labels.toList()
    }
}

fun search(n: Int): String {
    val s = Search((n and 15) + 4)
    return "<" + s.best(n and 31) + " " + s.scaled(n and 7) + " " + s.firstSquare(n and 63) + ">"
}

fun blend(n: Int): String = "<" + Blend(n and 15).mix(n and 7) + ">"
