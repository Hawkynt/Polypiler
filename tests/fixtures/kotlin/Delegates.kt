// Delegated properties (#2553): by lazy of the file, an object and a class, computed on the first
// read only, a nullable lazy whose value is null, a lazy whose body throws and runs again; and the
// vals with a getter and no backing field of the file and an object that a lazy is written out to.
// Each public function answers the same whether the state of the file is fresh or left by
// earlier calls, as the interpreter runs each call on its own and kotlinc runs them all in one.
// Written for this repository.
package delegates

private var runs = 0

private var nothingRuns = 0

private var reads = 0

private val squares: IntArray by lazy {
    runs++
    val table = IntArray(16)
    for (i in 0 until 16) table[i] = i * i
    table
}

private val nothing: String? by lazy {
    nothingRuns += 10
    null
}

private var attempts = 0

private val flaky: Int by lazy {
    attempts++
    if (attempts % 2 == 1) throw IllegalStateException("not yet")
    attempts * 100
}

private val counted: Int
    get() {
        reads += 1000
        return reads
    }

object Settings {
    val seed = 3
    var base = 3
    val scaled: Int by lazy { seed * 7 }
    val doubled get() = base * 2
}

class Picture(private val width: Int) {
    var made = 0
    val area: Long by lazy {
        made++
        width.toLong() * width
    }
}

fun square(a: Int): Int = squares[a and 15] + squares[1] + runs

fun absent(a: Int): Int = (nothing ?: "none").length + (nothing ?: "").length + nothingRuns + a

fun retried(a: Int): Int {
    val first = try {
        flaky
    } catch (e: IllegalStateException) {
        -1
    }
    return flaky + a + attempts * 1000 + (if (first == -1 || first == 200) 0 else 1)
}

fun getters(a: Int): Int = counted - counted + a

fun settings(a: Int): Int {
    Settings.base = a and 7
    return Settings.scaled + Settings.doubled
}

fun picture(a: Int): Long {
    val p = Picture(a and 1023)
    return p.area + p.area + p.made
}
