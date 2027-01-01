// Operator functions (#2388): a plane read and written with two indices through get and set, a
// compound assignment and a step of an element that evaluate the index once, a vector with the
// arithmetic, unary, comparison, in and invoke operators, steps of a variable through inc and dec,
// and plusAssign. Written for this repository.
package operators

class Plane(val width: Int, val height: Int) {
    private val pixels = IntArray(width * height)

    operator fun get(x: Int, y: Int): Int = pixels[y * width + x]

    operator fun set(x: Int, y: Int, value: Int) {
        pixels[y * width + x] = value
    }
}

class Vec(val x: Int, val y: Int) {
    operator fun plus(o: Vec): Vec = Vec(x + o.x, y + o.y)
    operator fun minus(o: Vec): Vec = Vec(x - o.x, y - o.y)
    operator fun times(k: Int): Vec = Vec(x * k, y * k)
    operator fun div(k: Int): Vec = Vec(x / k, y / k)
    operator fun rem(k: Int): Vec = Vec(x % k, y % k)
    operator fun unaryMinus(): Vec = Vec(-x, -y)
    operator fun inc(): Vec = Vec(x + 1, y)
    operator fun dec(): Vec = Vec(x - 1, y)
    operator fun compareTo(o: Vec): Int = (x * x + y * y) - (o.x * o.x + o.y * o.y)
    operator fun contains(k: Int): Boolean = k in y..x || k in x..y
    operator fun invoke(k: Int): Int = x * k + y
    operator fun not(): Boolean = x == 0 && y == 0
}

private fun show(v: Vec): String = "(${v.x}, ${v.y})"

class Tally {
    var count = 0
    var sum = 0

    operator fun plusAssign(k: Int) {
        count += 1
        sum += k
    }
}

fun planes(index: Int): String {
    val plane = Plane(4, 3)
    val seed = index % 100
    for (y in 0 until 3) {
        for (x in 0 until 4) {
            plane[x, y] = seed + x * 10 + y
        }
    }
    var n = 0
    plane[n++, 1] += 7
    plane[3, 2] *= 2
    val before = plane[1, 1]++
    val after = --plane[2, 0]
    return "${plane[0, 1]} ${plane[3, 2]} $before $after ${plane[1, 1]} ${plane[2, 0]} $n"
}

fun vectors(index: Int): String {
    val k = index % 50
    val a = Vec(k, 2)
    val b = Vec(1, -3)
    var c = a + b * 2 - -b
    c += Vec(1, 1)
    c /= 1
    val old = c++
    val new = ++c
    c--
    return "${show(c)} ${show(old)} ${show(new)} ${show(a % 3)} ${a < b} ${a >= b} ${k in a} ${3 in b} ${a(k)} ${!Vec(0, 0)} ${!a}"
}

fun tallies(index: Int): String {
    val tally = Tally()
    tally += index % 1000
    tally += 5
    tally += -2
    return "${tally.count} ${tally.sum}"
}
