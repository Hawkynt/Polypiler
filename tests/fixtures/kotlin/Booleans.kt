// BooleanArray (#2700): made empty and from values and by an initializer, read and written, its size,
// loops over it and its indices, the library's functions with a lambda, a property of a class and
// arrays of arrays; Dither's mask of placed cells and Telecine's combed rows. Written for this
// repository.
package booleans

class Placement(area: Int) {
    private val placed = BooleanArray(area)
    var count = 0

    fun place(c: Int): Boolean {
        if (placed[c]) return false
        placed[c] = true
        count++
        return true
    }

    fun free(): Int {
        var n = 0
        for (c in placed.indices) {
            if (placed[c]) continue
            n++
        }
        return n
    }
}

fun dither(n: Int): String {
    val area = (n and 15) + 1
    val p = Placement(area)
    var c = 0
    repeat(area * 2) {
        p.place(c)
        c = (c * 5 + 3) % area
    }
    return "<" + p.count + " " + p.free() + ">"
}

fun combed(n: Int): String {
    val width = 4
    val height = 3
    val mask = BooleanArray(width * height)
    for (y in 0 until height)
        for (x in 0 until width)
            if (((x + y + n) and 1) == 0 || x == n % width) mask[y * width + x] = true
    var rows = 0
    for (x in 0 until width)
        if (mask[x] && mask[width + x] && mask[2 * width + x]) rows++
    return "<" + rows + " " + mask.count { it } + " " + mask.size + ">"
}

fun made(n: Int): String {
    val fixed = booleanArrayOf(true, false, n > 0)
    val built = BooleanArray(5) { it % 2 == n % 2 }
    var text = ""
    for (b in fixed) text += if (b) "1" else "0"
    text += " "
    for (b in built) text += if (b) "1" else "0"
    return "<" + text + " " + built.any { it } + " " + built.all { it } + " " + fixed.none { it } + ">"
}

fun grid(n: Int): String {
    val cells = Array(3) { BooleanArray(3) }
    cells[n and 1][(n shr 1) and 1] = true
    cells[2][2] = !cells[2][2]
    var on = 0
    for (row in cells) for (cell in row) if (cell) on++
    return "<" + on + " " + cells[0][0] + ">"
}
