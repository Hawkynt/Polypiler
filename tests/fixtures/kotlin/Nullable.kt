// Nullable types (#2363): T? of numbers, strings, arrays, classes and enums; null, == null, safe calls
// and their chains, the elvis operator with a value, a return, a break and a throw, !!, smart casts
// after a test, nullable properties, parameters and defaults, and the text of null. Written for this
// repository.
package nullable

enum class Mode { OFF, ON }

class Node(val value: Int, var next: Node? = null) {
    fun last(): Node = next?.last() ?: this

    fun depth(): Int = 1 + (next?.depth() ?: 0)
}

data class Pick(val name: String?, val weight: Double?)

private fun parse(index: Int): Int? = if (index % 3 == 0) null else index * 2

private fun word(index: Int): String? = when (index and 3) {
    0 -> null
    1 -> "a"
    2 -> "bcd"
    else -> ""
}

private fun mode(index: Int): Mode? = if (index < 0) null else Mode.entries[index and 1]

fun elvis(index: Int): Int = (parse(index) ?: -1) + (word(index)?.length ?: 100)

fun smart(index: Int): Int {
    val value = parse(index)
    if (value == null) return -7
    return value + 1
}

fun smartAnd(index: Int): Boolean {
    val text = word(index)
    return text != null && text.length > 1 || text == null && index > 10
}

fun jumps(limit: Int): Int {
    var sum = 0
    for (i in 0 until (limit and 31)) {
        val value = parse(i) ?: continue
        if (value > 40) break
        sum += value
    }
    return sum
}

fun bang(index: Int): Int = parse(index)!! + 1

fun thrown(index: Int): Int = parse(index) ?: throw IllegalStateException("none")

fun equality(a: Int, b: Int): Int {
    var result = 0
    if (parse(a) == parse(b)) result += 1
    if (parse(a) != null) result += 2
    if (null == word(a)) result += 4
    if (word(a) == word(b)) result += 8
    if (mode(a - 2) == Mode.ON) result += 16
    if (parse(a) == 4) result += 32
    return result
}

fun texts(index: Int): String = "${parse(index)}/${word(index)}/${mode(index - 1)}"

fun chain(length: Int): Int {
    var head: Node? = null
    for (i in 1..(length and 15)) head = Node(i, head)
    return (head?.last()?.value ?: 0) * 100 + (head?.depth() ?: 0) + (head?.next?.next?.value ?: -1) * 1000
}

fun picks(index: Int): Int {
    val one = Pick(word(index), if (index % 2 == 0) null else index * 0.5)
    val two = Pick(word(index), if (index % 2 == 0) null else index * 0.5)
    var result = if (one == two) 1 else 0
    if (one.copy(name = null) == two) result += 2
    if (one.weight == null) result += 4
    result += (one.name?.length ?: 9) * 10
    return result
}

private fun pick(x: Int, fallback: Int? = null): Int = fallback ?: x

fun defaults(index: Int, flag: Boolean): Int {
    var best: Int? = null
    for (i in 0 until (index and 7)) {
        val candidate = parse(i) ?: continue
        if (best == null || candidate > best) best = candidate
    }
    return (best ?: -1) + if (flag) pick(0) else pick(0, 1000)
}

fun doubles(index: Int): Double {
    val value: Double? = if (index > 0) index / 4.0 else null
    return (value ?: 0.5) * 2.0
}

fun chars(index: Int): Int {
    val c: Char? = if (index > 0) 'a' + (index and 7) else null
    return c?.code ?: -1
}

fun arrays(index: Int): Int {
    val table: IntArray? = if (index > 0) IntArray(index and 7) else null
    return table?.size ?: -1
}
