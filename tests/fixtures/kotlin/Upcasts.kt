// Upcasts (#2921): the shapes MediaDroyd's FsFile and MediaItem take - a nullable class where its nullable
// interface is expected, through let and a callable reference, the nearest shared supertype of if, when and
// elvis branches, and a new read-only list of a subclass handed on as one of its supertype. Written for this
// repository.
package upcasts

interface Entry {
    val name: String
}

class Local(override val name: String) : Entry

open class Item(val id: Int)

class Movie(id: Int) : Item(id)

class Show(id: Int) : Item(id)

private fun parentOf(path: String?): Entry? = path?.let(::Local)

fun nameOf(n: Int): String {
    val path: String? = if (n % 3 == 0) null else "p" + n
    val local: Local? = if (n < 0) null else Local("l" + n)
    val entry: Entry? = local
    return "" + parentOf(path)?.name + " " + entry?.name + " " + (parentOf(null) == null)
}

private fun pick(n: Int): Item? = when {
    n % 4 == 0 -> Movie(n)
    n % 4 == 1 -> Show(n)
    else -> null
}

fun either(n: Int): String {
    val movie: Movie? = if (n % 2 == 0) Movie(n) else null
    val show: Show? = if (n % 3 == 0) Show(n * 10) else null
    val first = movie ?: show
    val chosen = if (n > 5) Movie(1) else Show(2)
    return "" + first?.id + " " + chosen.id + " " + pick(n)?.id + " " + (chosen is Movie)
}

private fun total(items: List<Item>): Int {
    var sum = 0
    for (item in items) sum += item.id
    return sum
}

fun lists(n: Int): String {
    val movies = listOf(Movie(n), Movie(n + 1), Movie(n * 2))
    val kept = total(movies.filter { it.id % 2 == 0 })
    val moved: List<Item> = movies.map { Movie(it.id + 1) }
    return "" + kept + " " + total(moved) + " " + moved.size
}
