// Collections of the standard library (#2364): List, MutableList and ArrayList, Set and Map with
// their mutable and linked kinds, listOf, setOf, mapOf with to, emptyList and type arguments, their
// size, indexing and search, adding and removing, for loops over them and over the keys and values
// of a map, in tests, equality by contents, their text, Pair and Triple with destructuring, and
// collections as properties of data classes; Math.floorDiv, Math.floorMod, floorDiv and mod. Written
// for this repository.
package collections

enum class Shape { DOT, LINE, BOX }

data class Tile(val x: Int, val y: Int, val tags: List<String> = emptyList())

data class Mark(val name: String?, val letter: Char, val next: Char?, val shape: Shape, val pair: Pair<Int, Boolean>)

class Shelf(val name: String) {
    val items = ArrayList<Int>()

    fun put(value: Int): Int {
        items += value
        return items.size
    }
}

private val names = listOf("zero", "one", "two", "three", "four")

private val primes = setOf(2, 3, 5, 7, 11, 13)

private val codes: Map<String, Int> = mapOf("a" to 1, "b" to 2, "c" to 3, "a" to 4)

fun sizes(index: Int): Int {
    val list = mutableListOf<Int>()
    for (i in 0 until (index and 15)) list.add(i * i)
    return list.size * 100 + (if (list.isEmpty()) 7 else list.last()) + (if (list.isNotEmpty()) list.first() else -1)
}

fun lookup(index: Int): String = names[index and 3] + "/" + (names.getOrNull(index) ?: "none") + "/" + names.indexOf("two") + names.lastIndex

fun outside(index: Int): Int = names[index].length

fun search(index: Int): Int {
    var found = 0
    if (index in primes) found += 1
    if (index !in primes) found += 10
    if (primes.contains(index and 7)) found += 100
    if ("b" in codes) found += 1000
    return found
}

fun counts(index: Int): Int {
    val seen = mutableSetOf<Int>()
    var added = 0
    for (i in 0 until (index and 31)) if (seen.add(i % 5)) added++
    seen.remove(3)
    return seen.size * 10 + added
}

fun keys(index: Int): String {
    val map = mutableMapOf<String, Int>()
    for (i in 0 until (index and 7)) map["k" + (i % 3)] = i
    map.put("z", index)
    var text = ""
    for (key in map.keys) text += key
    var sum = 0
    for (value in map.values) sum += value
    return text + "=" + sum + "/" + map.size + "/" + (map["k1"] ?: -1) + "/" + map.getOrDefault("q", 9) + "/" + map.containsKey("z")
}

fun values(index: Int): Int = (codes["a"] ?: 0) * 100 + (codes["d"] ?: 50) + codes.getValue("c") + (if (index > 0) codes.getValue("x") else 0)

fun removal(index: Int): String {
    val list = ArrayList<String>()
    for (i in 0 until (index and 7)) list += "e$i"
    if (list.isNotEmpty()) list.removeAt(0)
    list.remove("e3")
    list -= "e5"
    return list.toString()
}

fun stores(index: Int): Int {
    val list = mutableListOf(1, 2, 3)
    list[1] = index
    list[2] += 40
    val old = list.set(0, 9)
    return list[0] + list[1] + list[2] + old
}

fun storeOutside(index: Int): Int {
    val list = mutableListOf(1, 2, 3)
    list[index] = 5
    return list[0]
}

fun looping(index: Int): Int {
    var total = 0
    for (name in names) total += name.length
    for (prime in primes) if (prime > (index and 7)) total += prime
    val shapes = listOf(Shape.BOX, Shape.DOT)
    for (shape in shapes) total += shape.ordinal * 1000
    return total
}

fun changed(index: Int): Int {
    val list = mutableListOf(1, 2, 3, 4)
    var sum = 0
    for (value in list) {
        sum += value
        if (value == (index and 7)) list.add(value)
    }
    return sum
}

fun equality(index: Int): Int {
    var result = 0
    if (listOf(1, 2, index) == listOf(1, 2, 3)) result += 1
    if (setOf(index, 2) == setOf(2, 3)) result += 10
    if (mapOf("a" to index) == mapOf("a" to 4)) result += 100
    if (listOf(0.0) == listOf(-0.0)) result += 1000
    if (listOf(Double.NaN) == listOf(Double.NaN)) result += 10000
    return result
}

fun tiles(index: Int): Int {
    val a = Tile(index, 2, listOf("x", "y"))
    val b = Tile(index, 2, mutableListOf("x", "y"))
    val c = Tile(index and 1, 2)
    var result = 0
    if (a == b) result += 1
    if (a == c) result += 10
    if (c == Tile(index and 1, 2)) result += 100
    if (listOf(a, c).contains(Tile(index and 1, 2))) result += 1000
    return result + listOf(a, c).indexOf(Tile(index and 1, 2)) * 10000
}

fun texts(index: Int): String = "${listOf(index, 2)} ${setOf("a", "b")} ${mapOf(1 to "x", 2 to "y")} ${emptyList<Int>()} ${index to "p"} ${Triple(1, true, Shape.LINE)}"

fun pairs(index: Int): Int {
    val (a, b) = index to index * 2
    val p: Pair<Long, Int> = 5L to 6
    val t = Triple(1, 2, 3)
    var result = a + b + p.first.toInt() + p.second + t.third
    if ((1 to 2) == (1 to index)) result += 1000
    val (x, _, z) = t
    return result + x * 10 + z * 100
}

private fun place(index: Int): Pair<Int, Float> = if (index < 0) 0 to 1f else index to 0.5f

fun placed(index: Int): Float = place(index).second + place(index).first

fun shelf(index: Int): Int {
    val shelf = Shelf("s")
    for (i in 0 until (index and 7)) shelf.put(i)
    return shelf.items.size * 100 + shelf.items.indexOf(3)
}

fun copies(index: Int): String {
    val list = mutableListOf(3, 1, 3, index)
    val set = list.toSet()
    val back = set.toMutableList()
    back.add(0)
    val copy = ArrayList(list)
    copy.clear()
    return "$list $set $back $copy"
}

fun firstOfEmpty(index: Int): Int = if (index > 0) emptyList<Int>().first() else listOf(index).last()

fun floors(index: Int): Long = Math.floorDiv(index, 7) * 1000L + Math.floorMod(index, -5) * 100L + index.mod(3) + (index.toLong() * 3L).floorDiv(4L) + index.toLong().mod(6) * 10

fun floorsAtTheEdge(index: Int): Int = Math.floorDiv(Int.MIN_VALUE, index) + Math.floorMod(Int.MIN_VALUE, index) + Long.MIN_VALUE.floorDiv(index.toLong()).toInt()

fun marks(index: Int): String {
    val mark = Mark(if (index > 0) "m$index" else null, 'a' + (index and 7), if (index < 0) 'z' else null, Shape.entries[index and 1], index to (index > 2))
    return "$mark ${mark.letter} ${mark.copy(name = "n")} ${Tile(index, 2, listOf("t"))}"
}
