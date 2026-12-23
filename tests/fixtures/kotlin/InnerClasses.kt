// Inner classes (#2725): the instance of the class around them, reached through its members, through
// this@Outer and through a member of the same name the inner class hides. Written for this repository.
package innerclasses

class Reader(private val base: Int) {
    private var total = 0
    val name = "reader"
    private val first = Slot(second = false)
    private val second = Slot(second = true)

    private fun scaled(value: Int): Int = value * base

    private inner class Slot(val second: Boolean) {
        var index = -1
        val name = "slot"

        fun select(stream: Int): Int {
            if (stream == index) return 0
            index = stream
            total += scaled(stream)
            return if (second) total else -total
        }

        fun names(): String = name + " " + this@Reader.name + " " + this.name
    }

    inner class Counter(private val step: Int) {
        fun add(times: Int): Int {
            repeat(times) { total += step }
            return total
        }

        inner class Probe {
            fun read(): Int = total + step + base
        }

        fun probe(): Probe = Probe()
    }

    fun select(a: Int): Int = first.select(a) + second.select(a + 1)

    fun names(): String = first.names()

    fun counter(step: Int): Counter = Counter(step)
}

fun selected(a: Int): Int {
    val reader = Reader(3)
    return reader.select(a) * 7 + reader.select(a)
}

fun counted(a: Int): Int {
    val reader = Reader(a and 15)
    val counter = reader.Counter(2)
    val other = reader.counter(5)
    counter.add(a and 7)
    return other.add(1) * 100 + counter.probe().read()
}

fun named(a: Int): String = Reader(a).names()
