// buildList, buildSet and buildMap (#2835): the shapes MediaDroyd's PlaybackChain and its scanners take -
// a list filled in a loop and under conditions, a set of what was seen, a map of the first position of
// each key, a capacity, an early return@buildList, a builder in a builder, and the element types from the
// type arguments, the expected type or the first add. Written for this repository.
package builders

class Chain(val steps: Int) {
    fun stages(): List<String> = buildList {
        add("source")
        for (i in 1..steps) {
            when (i % 3) {
                0 -> add("filter" + i)
                1 -> addAll(listOf("decode" + i, "scale" + i))
                else -> if (size < 6) add("mix" + i)
            }
        }
        add("sink")
    }
}

fun squares(n: Int): String {
    val list = buildList(n and 7) {
        for (i in 0 until (n and 7)) add(i * i)
        if (isEmpty()) add(-1)
    }
    return "" + list + " " + list.size
}

fun seen(n: Int): String {
    val digits = listOf(n % 10, (n / 10) % 10, n % 3)
    val set = buildSet {
        digits.forEach { d -> if (d >= 0) add(d) }
        addAll(listOf(0, n and 1))
    }
    return "" + set + " " + set.size
}

fun positions(n: Int): String {
    val all = listOf("a", "b", "a", "c", "b", "d")
    val words = buildList { for (i in 0 until minOf(n and 7, all.size)) add(all[i]) }
    val map: Map<String, Long> = buildMap {
        for (w in words) {
            if (!containsKey(w)) put(w, size.toLong())
        }
        putAll(mapOf("z" to 9L))
        if (n % 2 == 0) remove("a")
    }
    return "" + map + " " + map.size
}

fun early(n: Int): String = "" + buildList<String> {
    add("first")
    if (n < 0) return@buildList
    addAll(setOf("second", "third"))
    if (n % 2 == 0) return@buildList
    add("last")
}

fun nested(n: Int): String = "" + buildList {
    add(buildList { add(n and 3); add(size) })
    add(buildList<Int> { this.add(n % 5); add(-1) })
    add(Chain(n and 7).stages().map { it.length })
}

fun capacity(n: Int): String {
    try {
        return "" + buildMap<Int, Int>(n % 4) { put(n, n * 2) }
    } catch (e: IllegalArgumentException) {
        return "refused " + e.message
    }
}
