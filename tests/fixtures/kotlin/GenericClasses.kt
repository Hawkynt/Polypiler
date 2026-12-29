// Generic classes of the file (#2728): one class per list of type arguments - a data class with a key
// of two types, the type arguments written in a type, inferred from the constructor's arguments and
// given at the call, two type parameters, a nested instantiation, a nullable and a list argument, a
// generic function over an instantiation, one used once and one named in a type but never made.
// Written for this repository.
package genericclasses

data class Place<K>(val key: K, val count: Int)

class Duo<A, B>(val first: A, val second: B) {
    fun swapped(): Duo<B, A> = Duo(second, first)
    fun describe(): String = "$first/$second"
}

class Holder<T>(val items: List<T>, var picked: T?) {
    fun size(): Int = items.size
    fun pick(index: Int): T? {
        picked = if (index in items.indices) items[index] else null
        return picked
    }
}

class Once<T>(val value: T) {
    fun twice(): String = "$value$value"
}

class Unmade<T>(val value: T)

private fun byGenre(genres: List<String>): List<Place<String>> = genres.map { Place(it, it.length) }

private fun byYear(years: List<Int>): List<Place<Int>> = years.map { Place(it, it % 7) }

private fun <K> keyOf(place: Place<K>): K = place.key

private fun none(): List<Unmade<Long>> = listOf()

fun genres(a: Int): Int = byGenre(listOf("rock", "jazz", "a".repeat(a and 7))).sumOf { it.count }

fun years(a: Int): Int = byYear(listOf(a, a + 1, a * 3)).sumOf { it.count + it.key }

fun stringText(a: Int): String = "${Place("g$a", a)}"

fun intText(a: Int): String = "${Place<Int>(a, a * 2)}"

fun written(a: Int): String {
    val place: Place<Long> = Place(a.toLong() * 3, a)
    return "$place"
}

fun copied(a: Int): String = "${Place("k", a).copy(count = a + 1)}"

fun equalPlaces(a: Int): Boolean = Place("k", a) == Place("k", 3)

fun destructured(a: Int): Int {
    val (key, count) = Place(a * 2, a)
    return key + count
}

fun swapped(a: Int): String = Duo(a, "x$a").swapped().describe()

fun nested(a: Int): Int {
    val outer = Duo(Place(a, a + 1), Place("n", a))
    return outer.first.count + outer.second.count + outer.swapped().describe().length
}

fun held(a: Int): String {
    val holder = Holder(listOf("p", "q", "r"), null)
    val picked = holder.pick(a)
    return "${holder.size()}:${picked ?: "none"}:${holder.picked}"
}

fun keyed(a: Int): Int = keyOf(Place(a, 0)) + keyOf(Place("abc", a)).length

fun once(a: Int): String = Once(a).twice()

fun unmade(a: Int): Int = none().size + a
