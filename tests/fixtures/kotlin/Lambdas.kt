// Function types and lambdas (#2365): (A) -> R and nullable function types, lambdas with it, named
// and unused parameters, trailing lambdas, labelled returns, captured variables changed inside, and
// the inline functions of the standard library - forEach, map, filter, any, all, none, count, sumOf,
// firstOrNull, first, indexOfFirst, maxOf, minOf, maxByOrNull, fold, joinToString, let, also, takeIf
// and takeUnless - with return, return@label and break inside them. Written for this repository.
package lambdas

data class Item(val name: String, val weight: Int)

class Counter(val step: (Int) -> Int) {
    var total = 0

    fun add(value: Int) {
        total += step(value)
    }
}

private fun inventory(): List<Item> = listOf(Item("pen", 3), Item("cup", 12), Item("box", 7), Item("key", 1))

private fun twice(value: Int, transform: (Int) -> Int): Int = transform(transform(value))

private fun choose(index: Int): (Int) -> Int {
    val scaled: (Int) -> Int = { x -> x * index }
    val shifted: (Int) -> Int = { x -> x - index }
    return if (index > 0) scaled else shifted
}

private fun maybe(index: Int): ((Int) -> Int)? {
    if (index % 2 != 0) return null
    return { x -> x + 100 }
}

fun calls(index: Int): Int {
    val square: (Int) -> Int = { it * it }
    val add = { a: Int, b: Int -> a + b }
    val skip: (Int, Int) -> Int = { _, b -> b }
    return square(index) + add(index, 1) + skip.invoke(5, index) + twice(index) { it + 3 } + choose(index)(2)
}

fun nullables(index: Int): Int = (maybe(index)?.invoke(index) ?: -1) + (maybe(index + 1)?.invoke(1) ?: -2)

fun captured(index: Int): Int {
    var count = 0
    val bump: () -> Unit = { count += index }
    bump()
    bump()
    val counter = Counter { it * 2 }
    counter.add(index)
    counter.add(3)
    return count * 1000 + counter.total
}

fun labelled(index: Int): Int {
    val clamp: (Int) -> Int = clamp@{
        if (it < 0) return@clamp 0
        if (it > 10) return@clamp 10
        it
    }
    return clamp(index) + clamp(index * 3)
}

fun loops(index: Int): String {
    val numbers = listOf(4, -1, index, 9, 2)
    var sum = 0
    numbers.forEach { sum += it }
    var weighted = 0
    numbers.forEachIndexed { at, value -> weighted += at * value }
    val doubled = numbers.map { it * 2 }
    val placed = numbers.mapIndexed { at, value -> at - value }
    val positive = numbers.filter { it > 0 }
    val other = numbers.filterNot { it > 0 }
    return "$sum $weighted $doubled $placed $positive $other"
}

fun tests(index: Int): String {
    val numbers = listOf(4, -1, index, 9, 2)
    return "${numbers.any { it > 8 }} ${numbers.all { it > -2 }} ${numbers.none { it == index * 2 }} ${numbers.count { it % 2 == 0 }} " +
        "${numbers.firstOrNull { it > index }} ${numbers.lastOrNull { it < index }} ${numbers.indexOfFirst { it == 9 }} ${numbers.indexOfLast { it > 100 }}"
}

fun sums(index: Int): String {
    val numbers = listOf(4, -1, index, 9, 2)
    return "${numbers.sumOf { it * it }} ${numbers.sumOf { it.toLong() * 1000000000 }} ${(numbers.sumOf { it / 4.0 } * 4).toInt()} " +
        "${numbers.maxOf { it * index }} ${numbers.minOf { it - index }} ${numbers.fold(1) { product, value -> product * value }}"
}

fun firstOf(index: Int): Int = listOf(4, -1, 9).first { it > index }

fun maxOfNone(index: Int): Int = listOf(1, 2, 3).filter { it > index }.maxOf { it }

fun weights(index: Int): String {
    val items = inventory()
    val heavy = items.maxByOrNull { it.weight * index }
    val light = items.minByOrNull { it.weight - index }
    val names = items.filter { it.weight > index }.joinToString("/") { it.name }
    return "${heavy?.name} ${light?.name} $names ${items.joinToString { "${it.weight}" }}"
}

fun early(index: Int): Int {
    listOf(3, 5, 8).forEach {
        if (it > index) return it
    }
    return -1
}

fun skipping(index: Int): String {
    val kept = listOf(1, 2, 3, 4, 5).map {
        if (it == index) return@map 0
        it * 10
    }
    var seen = 0
    listOf(1, 2, 3, 4, 5).forEach {
        if (it % 2 == index % 2) return@forEach
        seen += it
    }
    return "$kept $seen"
}

fun breaking(index: Int): Int {
    var total = 0
    for (round in 0 until 4) {
        listOf(1, 2, 3).forEach {
            if (round == index) return@forEach
            if (it == 3 && round == 2) return total
            total += it * (round + 1)
        }
    }
    return total
}

fun scoped(index: Int): String {
    val text: String? = if (index > 0) "x$index" else null
    var log = 0
    val length = text?.let { it.length * 2 } ?: -1
    val same = index.also { log = it + 7 }
    val kept = index.takeIf { it % 3 == 0 } ?: -3
    val dropped = index.takeUnless { it % 3 == 0 } ?: -4
    return "$length $same $log $kept $dropped ${index.let { it + 1 }}"
}

fun ranges(index: Int): String {
    val last = index and 15
    var total = 0
    (0 until last).forEach { total += it }
    val squares = (1..last).map { it * it }
    return "$total $squares ${(1..last).count { it % 2 == 0 }} ${"kotlin".count { it == 'o' || it == 'n' }}"
}

fun guarded(index: Int): Boolean = index > 0 && listOf(1, 2, 3).any { it == index } || index == -5 && listOf(7).all { it > index }
