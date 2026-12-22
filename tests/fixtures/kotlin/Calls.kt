// Trailing commas and named arguments (#2346): named arguments of functions, methods and constructors,
// mixed with positional ones, in and out of the order of the parameters, with defaults filling the
// rest, and evaluated in the order they stand in. Written for this repository.
package calls

private var counter = 0

private fun next(): Int {
    counter++
    return counter
}

fun weigh(
    a: Int,
    b: Int = 2,
    c: Int = a + b,
): Int = a * 100 + b * 10 + c

class Box(
    val width: Int,
    val height: Int = 1,
    var depth: Int = width,
) {
    fun scaled(by: Int = 2, plus: Int = 0): Int = (width * height * depth) * by + plus
}

fun positional(a: Int, b: Int): Int = weigh(a, b, a - b,)

fun named(a: Int, b: Int): Int = weigh(c = a, a = b)

fun mixed(a: Int, b: Int): Int = weigh(a, c = b)

fun inOrder(a: Int, b: Int): Int = weigh(
    a = a,
    b = b,
)

fun sourceOrder(a: Int): Int {
    counter = a and 255
    return weigh(c = next(), b = next(), a = next())
}

fun defaultsAfterNamed(a: Int): Int = weigh(b = a, a = 1)

fun boxes(a: Int, b: Int): Int {
    val box = Box(height = a and 15, width = b and 15)
    val other = Box(width = 3, depth = 2,)
    return box.scaled(plus = 1) + other.scaled(by = a and 7) + box.depth
}
