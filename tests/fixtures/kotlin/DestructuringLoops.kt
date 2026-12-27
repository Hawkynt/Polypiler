// Destructuring for loops (#2541): pairs, triples and data classes of a list, the index and the
// element of withIndex() over a list, an array and a string, the entries of a map in their order,
// names skipped with _, labelled jumps out of nested loops, and a withIndex() loop whose body
// assigns the variable it iterates; and destructured parameters of lambdas. Written for this
// repository.
package destructuringloops

data class Size(val width: Int, val height: Int)

fun pairs(a: Int): Int {
    var sum = 0
    for ((x, y) in listOf(a to 2, 3 to a, -1 to 7)) sum += x * y
    return sum
}

fun triples(a: Int): Long {
    var sum = 0L
    for ((x, y, z) in listOf(Triple(a, 2L, 3), Triple(4, a.toLong(), 6))) sum += x * y + z
    return sum
}

fun sizes(a: Int): Int {
    var area = 0
    for ((width, height) in listOf(Size(a, 3), Size(2, a), Size(5, 5))) area += width * height
    var widths = 0
    for ((width, _) in listOf(Size(a, 1), Size(4, 1))) widths += width
    return area + widths
}

fun indexedList(a: Int): Int {
    var sum = 0
    for ((i, x) in listOf(a, 10, -a, 100).withIndex()) sum += (i + 1) * x
    return sum
}

fun indexedArray(a: Int): Int {
    val values = intArrayOf(3, a, 5)
    var best = -1
    for ((i, x) in values.withIndex()) {
        if (x > values[0]) best = i
    }
    return best
}

fun indexedText(a: Int): String {
    var text = ""
    for ((i, c) in "kotlin".withIndex()) {
        if (i % 2 == (a and 1)) text += c
    }
    return text
}

fun indexedReassigned(a: Int): Int {
    var values = listOf(1, 2, 3)
    var sum = 0
    for ((i, x) in values.withIndex()) {
        values = listOf(a, a, a, a)
        sum += i * 10 + x
    }
    return sum + values.size
}

fun entries(a: Int): String {
    val map = mutableMapOf("b" to 2, "a" to 1)
    map["c"] = a
    var text = ""
    for ((key, value) in map) text += "$key=$value;"
    var keys = 0
    for ((key) in mapOf(1 to "x", 2 to "y")) keys += key
    var values = 0
    for ((_, value) in mapOf("x" to a, "y" to 3)) values += value
    return "$text$keys,$values"
}

fun nested(a: Int): Int {
    var sum = 0
    outer@ for ((i, x) in listOf(1, 2, 3, 4).withIndex()) {
        for ((y, z) in listOf(1 to 10, 2 to 20, 3 to 30)) {
            if (y == a) continue@outer
            if (x == 4) break@outer
            sum += i + x + z
        }
    }
    return sum
}

fun empty(a: Int): Int {
    var sum = a
    for ((x, y) in listOf<Pair<Int, Int>>()) sum += x + y
    for ((i, c) in "".withIndex()) sum += i + c.code
    return sum
}

fun lambdas(a: Int): Int {
    val pairs = listOf(1 to a, 5 to 4, a to 9)
    val best = pairs.lastOrNull { (x, y) -> x < y } ?: return -1
    var indexed = 0
    pairs.forEachIndexed { i, (x, _) -> indexed += i * x }
    val areas = listOf(Size(a, 2), Size(3, 3)).map { (width, height) -> width * height }
    return best.first + pairs.sumOf { (x, y) -> x * y } + indexed + areas.sumOf { it }
}
