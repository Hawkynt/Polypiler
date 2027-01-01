// Local functions that assign the variables of their function (#2695): Deinterlacer's search for the
// best pair through two local functions, every kind of assignment, an assignment before a throw and
// before a return, recursion, nullable and string variables, a local function in a lambda. Written for
// this repository.
package localwrites

fun search(a: Int, b: Int): Int {
    var weave = 0
    var weaveDiff = 255
    fun merge(value: Int, weight: Int) {
        if (weight <= weaveDiff) {
            weave = value
            weaveDiff = weight
        }
    }
    fun pair(u: Int, v: Int) = merge((u + v) shr 1, kotlin.math.abs(u - v))
    pair(a and 255, b and 255)
    pair(b and 127, a and 127)
    weaveDiff = minOf(weaveDiff + 1, 255)
    pair(a and 63, a and 31)
    return weave * 1000 + weaveDiff
}

fun kinds(a: Int): String {
    var n = a
    var total = 0L
    var text = ""
    var maybe: Int? = null
    fun step() {
        n++
        n += 2
        --n
        total += n
        text += n
        maybe = if (n % 2 == 0) n else null
    }
    step()
    step()
    return "$n,$total,$text,$maybe"
}

fun thrown(a: Int): Int {
    var n = 0
    fun bump(): Int {
        n += a
        if (n > 10) throw IllegalStateException("high")
        n *= 2
        return n
    }
    return try {
        bump() + bump() * 100
    } catch (e: IllegalStateException) {
        -n
    }
}

fun countdown(a: Int): Int {
    var calls = 0
    fun down(k: Int): Int {
        calls++
        if (k <= 0) return 0
        return k + down(k - 2)
    }
    val sum = down(a and 15)
    return sum * 100 + calls
}

fun nested(a: Int): Int {
    var log = 0
    fun inner(x: Int) {
        log = log * 10 + x
    }
    fun outer(x: Int) {
        inner(x)
        inner(x + 1)
        log += 1
    }
    outer(a and 7)
    outer(3)
    return log
}

fun lambdas(a: Int): Int {
    var best = Int.MIN_VALUE
    listOf(a, -a, a * 3, 7).forEach { v ->
        fun keep(x: Int) {
            if (x > best) best = x
        }
        keep(v)
    }
    return best
}

// A class with a local function in a function of its companion, as the deinterlacers are objects.
class Weaver(val bias: Int) {
    companion object {
        fun weave(a: Int): Int {
            var acc = 0
            fun add(x: Int) {
                acc += x
            }
            for (i in 0 until (a and 7)) add(i)
            return acc
        }
    }
}

fun weaver(a: Int): Int = Weaver.weave(a) + Weaver(a).bias

// A local function named check, called as a statement, which hides the library's check (#2696): the
// shape of Deinterlacer's yadif.
fun scored(a: Int): Int {
    var best = 40
    var pred = 0
    fun check(j: Int): Boolean {
        val score = (a xor j) and 63
        if (score >= best) return false
        best = score
        pred = j
        return true
    }
    if (check(-1)) check(-2)
    if (check(1)) check(2)
    return best * 100 + pred
}
