// Object expressions (#2368): an interface implemented where the value is made, with a default member
// and a private state of its own; an abstract class derived from with the base constructor's
// arguments; a fun interface passed as an argument; object expressions returned from a function, made
// in a lambda and in an object, each reading the values of its function. Written for this repository.
package objectexpressions

interface Shape {
    val name: String
    fun area(): Int
    fun describe(): String = "$name ${area()}"
}

abstract class Counter(val start: Int) {
    abstract fun step(): Int
    fun next(): Int = start + step()
}

fun interface Op {
    fun apply(x: Int): Int
}

private fun rectangle(w: Int, h: Int): Shape = object : Shape {
    override val name = "rect"
    override fun area(): Int = w * h
    override fun describe(): String = "big " + area()
}

private fun applied(op: Op, x: Int): Int = op.apply(x)

object Factory {
    private fun twice(x: Int): Int = x * 2

    fun square(side: Int): Shape = object : Shape {
        override val name = "sq"
        override fun area(): Int = twice(side) * side / 2
    }
}

fun shapes(index: Int): String {
    val offset = index % 7
    val circle = object : Shape {
        private var calls = 0
        override val name: String get() = "c$offset"
        override fun area(): Int {
            calls += 1
            return offset * 3 + calls
        }
    }
    val first = circle.area()
    return "${circle.describe()} $first ${rectangle(index, 2).describe()} ${Factory.square(index % 100).describe()}"
}

fun counters(index: Int): String {
    val by = index % 5
    val counter = object : Counter(index) {
        override fun step(): Int = by + 1
    }
    val ops = listOf(1, 2, 3).map { k -> applied(object : Op {
        override fun apply(x: Int): Int = x * k + by
    }, index % 1000) }
    return "${counter.next()} ${ops.sumOf { it }}"
}
