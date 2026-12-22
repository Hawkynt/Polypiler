// Classes declared inside functions (#2683): a data class used in its function, a class with a
// method, data classes in a list, compared and printed, one local class using another, local classes
// in a block, a lambda and a local function, in a function of an object and of a class, and two
// functions with local classes of one name. The shapes of MovieStacking and MediaNamer. Written for
// this repository.
package localclasses

class Name(val text: String)

fun plus(a: Int): Int {
    data class P(val x: Int)
    return P(a).x + 1
}

fun doubled(a: Int): Int {
    class P(val y: Int) {
        fun twice() = y * 2L
    }
    return (P(a).twice() % 1000L).toInt()
}

fun listed(a: Int): String {
    data class Volume(val key: String, val volume: Int)
    val volumes = listOf(Volume("a", a), Volume("b", 2), Volume("a", 1))
    val first = volumes.filter { it.key == "a" }
    return "" + first + (volumes[1] == Volume("b", 2)) + (volumes[0] == Volume("a", 0)) + first.size
}

fun linked(a: Int): Int {
    data class P(val x: Int)
    class Q(val p: P) {
        fun get(): P = P(p.x % 100 + 1)
    }
    return Q(P(a)).get().x
}

fun blocked(a: Int): Int {
    if (a > 0) {
        data class P(val x: Int)
        return P(a % 1000).x * 2
    }
    return 0
}

fun lambdas(a: Int): Int = listOf(a % 1000, 2).sumOf {
    data class P(val x: Int)
    P(it).x + 1
}

fun locals(a: Int): Int {
    fun g(b: Int): Int {
        data class P(val x: Int)
        return P(b % 1000).x * 3
    }
    return g(a)
}

object Namer {
    fun named(a: Int): String {
        data class Part(val n: Int, val name: Name)
        val part = Part(a, Name("x$a"))
        return part.name.text + part.n
    }
}

class Stacker(val base: Int) {
    fun stacked(a: Int): Int {
        data class P(val z: Int)
        return P(a % 1000).z + base
    }
}

fun objects(a: Int): String = Namer.named(a) + Stacker(10).stacked(a)

fun first(a: Int): Int {
    data class P(val x: Int)
    return P(a % 1000).x
}

fun second(a: Int): Int {
    data class P(val x: Int, val y: Int)
    return P(a % 1000, 1).y + first(a)
}
