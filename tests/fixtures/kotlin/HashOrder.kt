// HashMap and HashSet whose order nothing reads (#2727): a cache by key, a set of seen values, read and
// written one entry at a time. Written for this repository.
package hashorder

class Shapes {
    private val shapes = HashMap<Int, Int>()
    private val seen = hashSetOf<String>()

    fun store(key: Int, shape: Int): Int {
        if (key != 0 && shapes[key] == shape) return -1
        val previous = shapes[key] ?: 0
        shapes.remove(key)
        shapes.put(key, shape)
        return previous
    }

    fun mark(name: String): Boolean = seen.add(name) && name in seen

    fun cached(key: Int): Int = (shapes[key] ?: (key * 3).also { shapes[key] = it }) + shapes.getOrDefault(key + 1, 7)

    fun count(): Int = shapes.size * 100 + seen.size

    fun reset() {
        shapes.clear()
        seen.clear()
    }
}

fun stored(a: Int, b: Int): Int {
    val shapes = Shapes()
    val first = shapes.store(a and 7, b)
    val second = shapes.store(a and 7, b + 1)
    val third = shapes.store(b and 3, a)
    return first + second * 10 + third * 100 + shapes.count() * 1000
}

fun marked(a: Int): String {
    val shapes = Shapes()
    val names = listOf("a", "b", "a", "c$a")
    val marks = names.map { shapes.mark(it) }
    val cached = shapes.cached(a) + shapes.cached(a)
    val before = shapes.count()
    shapes.reset()
    return "$marks $cached $before ${shapes.count()}"
}

fun counted(a: Int): Int {
    val local = HashMap<String, Int>()
    for (i in 0 until (a and 15)) {
        local["k" + (i % 5)] = local.getOrDefault("k" + (i % 5), 0) + i
    }
    return local.size * 1000 + (local["k1"] ?: -1) + (if (local.containsKey("k4")) 500 else 0)
}
