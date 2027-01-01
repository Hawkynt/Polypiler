// toMap, associate, singleOrNull, filterKeys, filterValues and toSortedMap (#3758): the shapes of
// MediaDroyd's MpvShader, MpvShaders and ShaderFolder - numeric parameters read into a map, a stack that
// ends with one value, a library of shader files filtered by name, sorted ignoring case and mapped, the
// choices it offers, and a folder's files read by name. Written for this repository.
package mapmembers

fun parameters(n: Int): String {
    val parameters = listOf("width" to "" + (n and 15), "mode" to "fast", "height" to "" + (n % 7), "width" to "" + (n and 3))
    val values = parameters.mapNotNull { (k, v) -> v.toIntOrNull()?.let { k to it } }.toMap()
    return "" + values + " " + values.size
}

fun single(n: Int): String {
    val stack = mutableListOf<Int>()
    for (i in 0 until (n and 3)) stack.add(i * n)
    return "" + stack.singleOrNull() + " " + setOf(n, n and 1).singleOrNull()
}

private fun isShader(name: String): Boolean = name.endsWith(".glsl")

fun library(n: Int): String {
    val names = listOf("Sharpen.glsl", "blur.glsl", "notes.txt", "BLUR.glsl", "_debug.glsl", "anime4k.glsl", "Zoom.glsl")
    val files = names.filterIndexed { i, _ -> ((n shr i) and 1) == 0 }.associate { it to "" + it.length }
    val library = files.filterKeys(::isShader).toSortedMap(String.CASE_INSENSITIVE_ORDER).mapValues { (name, text) -> name.lowercase() + text }
    val choices = library.filterValues { it.length > 12 }.keys.toList()
    return "" + library + " " + choices
}

fun natural(n: Int): String {
    val sorted = mapOf(n to "n", n and 7 to "low", -n to "minus", 0 to "zero").toSortedMap()
    val words = mapOf("b" to n, "B" to 2, "a" to 3, "\u00E9" to 4).toSortedMap()
    return "" + sorted + " " + words + " " + sorted.keys.toList()
}

fun folder(n: Int): String {
    val files = listOf("a.glsl", "b.glsl", "a.glsl").filterIndexed { i, _ -> i < (n and 3) }
    val read = files.associate { it to it.length + n }
    return "" + read + " " + read.filterValues { it % 2 == 0 }.size + " " + files.map { it to it.length }.toMap().keys.toList()
}
