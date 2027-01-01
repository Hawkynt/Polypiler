// The everyday members of String and of the arrays of numbers (#2582), as kotlin.text and
// kotlin.collections define them on the JVM: blankness and trim over Kotlin's white space, prefixes,
// suffixes and substrings around a delimiter, the searches with Java's clamping of the start, padding,
// take and drop, replace, copies of arrays and copyInto, the elements at an index, the largest, the
// smallest and the sum. The shapes of MediaDroyd's MediaFiles, Languages, Histogram and the decoders.
// Each public function answers the same whether the state of the file is fresh or left by earlier
// calls. Written for this repository.
package members

private val SPACES = charArrayOf(' ', '\t', '\u000B', '\u001C', '\u001F', 0x85.toChar(), '\u00A0', '\u2007', '\u3000', 'x')

private fun spaced(a: Int): String {
    val left = SPACES[(a and 0xff) % SPACES.size]
    val right = SPACES[((a shr 8) and 0xff) % SPACES.size]
    return "" + left + left + "a b" + right
}

fun trims(a: Int): Int {
    val s = spaced(a)
    val blank = if (("" + SPACES[(a and 0xff) % SPACES.size]).isBlank()) 1000 else 0
    val empty = if (s.trim().isEmpty()) 10000 else if (s.isNotEmpty()) 20000 else 0
    return s.trim().length * 100 + s.trimStart().length * 10 + s.trimEnd().length + blank + empty
}

private val NAMES = arrayOf("movie.part1.mkv", "README", ".hidden", "a.b.", "", "x.tar.gz")

private class Parsed(val base: String, val extension: String)

private fun parse(name: String): Parsed = Parsed(name.substringBeforeLast("."), name.substringAfterLast('.'))

fun around(a: Int): Int {
    val name = NAMES[(a and 0xff) % NAMES.size]
    val parsed = parse(name)
    val extension = parsed.extension
    val base = parsed.base
    val first = name.substringBefore('.')
    val rest = name.substringAfter(".", "none")
    val missing = name.substringAfterLast(".", "?")
    return extension.length * 10000 + base.length * 1000 + first.length * 100 + rest.length * 10 + missing.length
}

fun affixes(a: Int): Int {
    val path = if (a and 1 == 0) "/storage/emulated/0/Movies" else "Movies/old.bak"
    val inner = path.removePrefix("/storage/").removeSuffix(".bak")
    val kept = path.removePrefix("nothing").removeSuffix("")
    return inner.length * 100 + kept.length
}

fun searches(a: Int): Int {
    val s = "abcabcab"
    val from = (a and 0xff) % 12 - 2
    val forward = s.indexOf("ca", from) + 1
    val backward = s.lastIndexOf("ab", from) + 1
    val char = s.indexOf('c', from) + 1
    val charBack = s.lastIndexOf('b', from) + 1
    val plain = s.indexOf("b") + s.lastIndexOf('a') + s.lastIndexOf("") + s.indexOf("zz")
    return forward * 100000 + backward * 10000 + char * 1000 + charBack * 100 + plain
}

fun pads(a: Int): Int {
    val n = (a and 0xff) % 8 - 1
    return try {
        val padded = "ab".padStart(n, '0') + "|" + "cd".padEnd(n) + "|" + "e".repeat(n)
        padded.length * 10 + padded.indexOf('|')
    } catch (e: IllegalArgumentException) {
        -1
    }
}

fun takes(a: Int): Int {
    val s = "kotlin"
    val n = (a and 0xff) % 9 - 1
    return try {
        s.take(n).length * 1000 + s.drop(n).length * 100 + s.takeLast(n).length * 10 + s.dropLast(n).length
    } catch (e: IllegalArgumentException) {
        -1
    }
}

fun ends(a: Int): Int {
    val s = NAMES[(a and 0xff) % NAMES.size]
    return try {
        val at = s.getOrNull((a shr 8) and 7)
        val got = if (at == null) 0 else if (at == '.') 1 else 2
        s.first().code * 1000 + s.last().code + got * 1000000
    } catch (e: NoSuchElementException) {
        -1
    }
}

fun replaces(a: Int): Int {
    val s = NAMES[(a and 0xff) % NAMES.size]
    val dots = s.replace(".", "::")
    val chars = s.replace('a', 'o')
    val none = s.replace("", "-")
    return dots.length * 10000 + chars.indexOf('o') * 100 + none.length
}

private var cached: String? = null

fun empties(a: Int): Int {
    cached = if (a and 1 == 0) null else "set"
    return cached.orEmpty().length
}

fun copies(a: Int): Int {
    val source = intArrayOf(5, -3, 9, 9, 0, 7)
    val n = (a and 0xff) % 9
    val longer = source.copyOf(n)
    val whole = source.copyOf()
    whole[0] = 100
    var sum = 0
    for (v in longer) sum = sum * 3 + v
    return sum + whole[0] + source[0] * 1000 + longer.size * 100000
}

fun ranges(a: Int): Int {
    val bytes = byteArrayOf(1, 2, 3, 4, 5)
    val from = (a and 0xff) % 7 - 1
    val to = 6 - ((a shr 3) and 7)
    return try {
        val part = bytes.copyOfRange(from, to)
        part.size * 100 + part.sum()
    } catch (e: IllegalArgumentException) {
        -1
    } catch (e: IndexOutOfBoundsException) {
        -2
    }
}

fun into(a: Int): Int {
    val source = intArrayOf(1, 2, 3, 4)
    val target = IntArray(6) { 9 }
    val offset = (a and 0xff) % 5 - 1
    return try {
        source.copyInto(target, offset, 1, 3)
        source.copyInto(source, destinationOffset = 1, endIndex = 3)
        var code = 0
        for (v in target) code = code * 10 + v
        code + source[3] * 10000000
    } catch (e: IndexOutOfBoundsException) {
        -1
    }
}

fun elements(a: Int): Int {
    val values = if (a and 1 == 0) IntArray(0) else intArrayOf(a and 0xff, -(a and 0xf), 40)
    val at = (a shr 4) and 3
    val got = values.getOrElse(at) { it * -10 }
    val or = values.getOrNull(at) ?: -1
    val most = values.maxOrNull() ?: -100
    val least = values.minOrNull() ?: -100
    val firstOne = if (values.isEmpty()) 0 else values.first() + values.last()
    return got * 100000 + or * 1000 + most + least + firstOne + if (values.isNotEmpty()) 7 else 0
}

fun sums(a: Int): Int {
    val ints = intArrayOf(Int.MAX_VALUE, a, 1)
    val bytes = byteArrayOf(127, 127, (a and 0x7f).toByte())
    val longs = longArrayOf(a.toLong(), Long.MAX_VALUE)
    val equal = if (ints.contentEquals(intArrayOf(Int.MAX_VALUE, a, 1))) 1 else 0
    val listed = ints.toList().size
    return ints.sum() + bytes.sum() + (longs.sum() shr 40).toInt() + equal + listed
}
