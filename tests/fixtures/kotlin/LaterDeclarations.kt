// Declarations used before their line (#2702): the constants of the file, an object and a companion
// read by initializers above them, and fields initialised by constructor calls of classes declared
// further down - nested, private, in an object; MotionInterpolation's weights and
// PlaybackStatistics's rings. Written for this repository.
package laterdeclarations

val steps = IntArray(STEP_COUNT) { (it + 1) * STEP }

const val STEP_COUNT = 3
const val STEP = 5

object Window {
    fun weight(index: Int): Int = WEIGHTS[index and (WEIGHTS.size - 1)]

    private val WEIGHTS = IntArray(SIZE * SIZE) { index ->
        fun ramp(i: Int) = 2 * minOf(i, SIZE - 1 - i) + 1
        4 * ((ramp(index % SIZE) * ramp(index / SIZE) + 8) / 16)
    }

    private const val SIZE = 4
}

class Statistics(capacity: Int) {
    private val times = Ring(capacity)
    private val shown = Ring(capacity + 1)
    private val random = Noise.Random()

    fun push(v: Int): String {
        times.add(v)
        shown.add(v + random.next())
        return "" + times.size() + "/" + shown.sum()
    }

    private class Ring(private val capacity: Int) {
        private val items = IntArray(capacity)
        private var count = 0
        fun add(v: Int) {
            items[count % capacity] = v
            count++
        }
        fun size(): Int = minOf(count, capacity)
        fun sum(): Int {
            var s = 0
            for (i in 0 until size()) s += items[i]
            return s
        }
    }
}

object Noise {
    class Random {
        private var state = SEED
        fun next(): Int {
            state = (state * 7 + 3) % 11
            return state
        }
    }

    const val SEED = 2
}

class Tables {
    companion object {
        val squares = IntArray(COUNT) { it * it }
        const val COUNT = 6
    }
}

fun window(n: Int): String = "<" + Window.weight(n) + " " + steps[(n and 1) + 1] + " " + steps.size + ">"

fun statistics(n: Int): String {
    val s = Statistics((n and 3) + 1)
    var text = ""
    for (v in 1..4) text += s.push(v * n) + " "
    return "<" + text.trim() + ">"
}

fun tables(n: Int): String = "<" + Tables.squares[n and 3] + " " + Tables.squares.size + " " + Noise.SEED + ">"
