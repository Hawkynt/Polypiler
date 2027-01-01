// Data classes (#2347): equality over the properties of the primary constructor - doubles and floats
// as Double.equals compares them, strings, enums, nested data classes by their own equality, other
// classes by identity - copy with named arguments, componentN and destructuring declarations, val and
// var properties, a body with members. Written for this repository.
package dataclasses

enum class Scale { MS, NS }

class Handle(val id: Int)

data class Size(val width: Int, val height: Int) {
    val area: Int get() = width * height

    fun scaled(by: Int): Size = Size(width * by, height * by)
}

data class Sample(val value: Double, val weight: Float, val unit: Scale, val label: String)

data class Framed(val size: Size, var frames: Long, val handle: Handle)

private fun sample(a: Double, b: Int): Sample = Sample(a, b.toFloat(), if (b > 0) Scale.MS else Scale.NS, if (b and 1 == 0) "even" else "odd")

fun sizes(a: Int, b: Int): Int {
    val one = Size(a, b)
    val two = Size(a, b)
    val three = one.copy(height = b + 1)
    var result = 0
    if (one == two) result += 1
    if (one != three) result += 2
    if (one === two) result += 4
    if (three.copy(height = b) == one) result += 8
    if (one.scaled(2) == Size(a * 2, b * 2)) result += 16
    return result * 1000 + one.area
}

fun samples(a: Double, b: Int): Int {
    val one = sample(a, b)
    val two = sample(a, b)
    val other = one.copy(value = -a)
    var result = 0
    if (one == two) result += 1
    if (one == other) result += 2
    if (one.copy(unit = Scale.NS) == two) result += 4
    if (one.copy(label = "x") != two) result += 8
    return result
}

fun destructure(a: Int, b: Int): Int {
    val (width, height) = Size(a, b)
    val (_, h2) = Size(b, a).scaled(3)
    var (w3, _) = Size(a and 255, 0)
    w3 += 1
    return width * 7 + height * 3 + h2 + w3 + Size(a, b).component2()
}

fun framed(a: Int, n: Long): Long {
    val handle = Handle(a)
    val one = Framed(Size(a, a), n, handle)
    val two = Framed(Size(a, a), n, handle)
    val three = Framed(Size(a, a), n, Handle(a))
    var result = 0L
    if (one == two) result += 1
    if (one != three) result += 2
    two.frames += 1
    if (one != two) result += 4
    val (size, frames) = two
    return result * 100 + size.area + frames
}
