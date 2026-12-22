// Final classes (#2338): primary constructors with val, var and plain parameters and defaults,
// properties with initializers, a private setter and getters without a field, init blocks run in
// declaration order with the initializers, member functions with overloads, this, private members, a
// companion object with constants, state and functions, a class nested in another, a class without a
// body, identity as the equality of a class, and properties an init block assigns (#2555). Written
// for this repository.
package classes

class Counter(val start: Int, var step: Int = 1, label: Int = 0) {
    var value = start
    private var calls = 0
    val labelled = label * 100
    var limit: Long = 10L
        private set

    init {
        value += label
    }

    val doubled: Int get() = value * 2

    val big: Boolean
        get() {
            return value > LIMIT
        }

    fun tick(): Int {
        value += step
        calls++
        return value
    }

    fun tick(times: Int): Int {
        repeat(times and 15) { tick() }
        return this.value
    }

    fun calls(): Int = calls

    fun raise(by: Long) {
        limit += by
    }

    fun same(other: Counter): Boolean = this === other

    private fun hidden(): Int = 3

    fun useHidden(): Int = hidden() + this.hidden() + step

    companion object {
        const val LIMIT = 50
        private var made = 0

        fun make(start: Int): Counter {
            made++
            return Counter(start, 2)
        }

        fun made(): Int = made

        fun reset() {
            made = 0
        }
    }
}

class Point(val x: Int, val y: Int) {
    fun plus(other: Point): Point = Point(x + other.x, y + other.y)

    class Box(val point: Point, var scale: Int) {
        fun area(): Int = point.x * point.y * scale
    }
}

class Order(a: Int) {
    var x = a

    init {
        x *= 2
    }

    val y = x + 1

    init {
        x += y
    }
}

class Marker

fun counter(start: Int, step: Int, n: Int): Int {
    val c = Counter(start, step)
    c.tick(n)
    return c.value * 1000 + c.calls()
}

fun defaults(start: Int): Int {
    val a = Counter(start)
    val b = Counter(start, 3, 4)
    return a.step + b.labelled + b.value + a.doubled + if (b.big) 1 else 0
}

fun privateSetter(by: Long): Long {
    val c = Counter(0)
    c.raise(by)
    c.raise(1L)
    return c.limit
}

fun companion(start: Int): Int {
    Counter.reset()
    val first = Counter.make(start)
    val second = Counter.make(start + 1)
    return Counter.made() * 10 + first.step + second.start + Counter.LIMIT
}

fun steps(start: Int): Int {
    val c = Counter(start, 5)
    c.step = c.step * 2
    c.step++
    c.value -= 1
    return c.tick() + c.useHidden()
}

fun points(a: Int, b: Int): Int {
    val p = Point(a, b).plus(Point(1, 2))
    val box = Point.Box(p, 3)
    box.scale += 1
    return box.area()
}

fun order(a: Int): Int {
    val o = Order(a)
    return o.x * 100 + o.y
}

fun identity(a: Int): Int {
    val p = Point(a, a)
    val q = Point(a, a)
    val r = p
    val m = Marker()
    val n = Marker()
    var result = 0
    if (p == q) result += 1
    if (p === r) result += 2
    if (p != q) result += 4
    if (m !== n) result += 8
    if (Counter(a).same(Counter(a))) result += 16
    return result
}

class Raster(width: Int, height: Int, maxPixels: Int) {
    private val step: Int
    val outWidth: Int
    val outHeight: Int

    init {
        var s = 1
        while ((width / s).toLong() * (height / s) > maxPixels) s++
        step = s
        outWidth = width / s
        this.outHeight = height / s
    }

    val pixels = outWidth * outHeight

    fun describe(): String = "${outWidth}x$outHeight by $step of $pixels"
}

fun raster(size: Int): String = Raster(size and 4095, (size shr 3) and 2047, 1000).describe()
