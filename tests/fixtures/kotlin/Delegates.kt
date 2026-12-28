// Delegated properties (#2553): by lazy of the file, an object and a class, computed on the first
// read only, a nullable lazy whose value is null, a lazy whose body throws and runs again; and the
// vals with a getter and no backing field of the file and an object that a lazy is written out to.
// Each public function answers the same whether the state of the file is fresh or left by
// earlier calls, as the interpreter runs each call on its own and kotlinc runs them all in one.
// Observed, vetoable and own delegates (#2566) of the file, an object and a class: the old and the
// new value, a veto that keeps the old value, the property's name, a delegate made once, and a
// delegated property read before any write. Written for this repository.
package delegates

import kotlin.properties.Delegates
import kotlin.reflect.KProperty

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

private var log = 0

private var observed: Int by Delegates.observable(1) { _, old, new -> log = old * 10 + new }

private var level: Int by Delegates.vetoable(0) { _, _, new -> new >= 0 }

private var seen = ""

private var named: Int by Delegates.observable(0) { property, _, new -> seen = property.name + new }

private var creations = 0

class Doubling(private var stored: Int) {
    init {
        creations++
    }

    operator fun getValue(thisRef: Any?, property: KProperty<*>): Int = stored + property.name.length

    operator fun setValue(thisRef: Any?, property: KProperty<*>, value: Int) {
        stored = value * 2
    }
}

private var twice: Int by Doubling(1)

object Volume {
    var hits = 0
    var level: Int by Delegates.observable(0) { _, old, new -> hits += new - old }
}

class Gauge(start: Int) {
    val fixed: Int by Doubling(start)
    var reading: Int by Delegates.vetoable(0) { _, _, new -> new >= 0 }
}

fun observedLog(a: Int): Int {
    observed = 1
    log = 0
    observed = a
    return log
}

fun vetoed(a: Int): Int {
    level = a and 1023
    val first = level
    level = a
    return first * 10000 + level
}

fun propertyName(a: Int): Int {
    named = a
    return seen.length * 1000 + seen[0].code
}

fun delegated(a: Int): Int {
    twice = 1
    val before = twice
    twice = a and 255
    return before * 1000 + twice
}

fun volume(a: Int): Int {
    Volume.level = 0
    Volume.hits = 0
    Volume.level = a and 255
    Volume.level = (a and 255) + 3
    return Volume.hits
}

fun gauge(a: Int): Long {
    val before = creations
    val g = Gauge(a and 7)
    val initial = g.reading
    g.reading = a
    return (g.fixed + g.fixed) * 1000L + g.reading + initial * 7 + (creations - before) * 100000000L
}
