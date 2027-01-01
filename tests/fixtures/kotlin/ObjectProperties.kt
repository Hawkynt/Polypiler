// Object expressions as the values of properties (#3383): of a class, whose instance the object holds,
// of an object, of a companion and of the file, over an interface and over a class with arguments, with
// the order their init blocks run in. The shapes of MediaDroyd's StateStore.None, its players' listeners
// and its stores held in memory. Each public function answers the same whether the state of the file is
// fresh or left by earlier calls. Written for this repository.
package objectproperties

interface Listener {
    fun on(x: Int): Int
}

open class Base(val base: Int) {
    open fun value(): Int = base
    fun twice(): Int = value() * 2
}

private var log = ""

private fun note(text: String) {
    log += "$text "
}

class Counter(val k: Int) {
    init { note("C$k-before") }

    private var n = 0

    private val listener = object : Listener {
        init { note("C$k.l") }

        override fun on(x: Int): Int {
            n += x + k
            return n
        }
    }

    init { note("C$k-after") }

    fun f(a: Int): Int = listener.on(a)
}

object Registry {
    val doubled = object : Listener {
        override fun on(x: Int): Int = x * later()
    }

    private fun later(): Int = factor

    private const val factor = 4
}

class Store(val size: Int) {
    companion object {
        val None = object : Listener {
            override fun on(x: Int): Int = -x - hidden
        }

        private val hidden = 5
    }
}

val top = object : Listener {
    override fun on(x: Int): Int = x + after
}

private val after = 30

val derived = object : Base(3) {
    override fun value(): Int = super.value() + base
}

class Mixed(k: Int, val w: Int, var m: Int, text: String) {
    val size = k + 1

    val reads = object : Listener {
        override fun on(x: Int): Int = x + k + size + w + m + text.length + helper(x) + this@Mixed.w
    }

    var current: Listener = object : Listener {
        override fun on(x: Int): Int {
            m += x
            return m
        }
    }

    private fun helper(q: Int): Int = q * 1000

    fun swap(): Int {
        val old = current
        current = object : Listener {
            override fun on(x: Int): Int = old.on(x) * 2 + w
        }
        return current.on(1)
    }
}

fun captures(a: Int): Int {
    val counter = Counter(10)
    return counter.f(a) + counter.f(2)
}

fun apart(a: Int): String {
    val one = Counter(10)
    val other = Counter(20)
    return "${one.f(a)} ${other.f(a)} ${one.f(0)}"
}

fun order(): String {
    log = ""
    Counter(1)
    Counter(2)
    return log
}

fun statics(a: Int): String = "${Registry.doubled.on(a)} ${Registry.doubled === Registry.doubled} ${Store.None.on(a)} ${top.on(a)} ${derived.twice()}"

fun mixed(a: Int): String {
    val mixed = Mixed(1, 2, 3, "four")
    mixed.m = a
    return "${mixed.reads.on(1)} ${mixed.current.on(5)} ${mixed.swap()} ${mixed.m}"
}
