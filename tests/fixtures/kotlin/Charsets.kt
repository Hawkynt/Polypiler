// Charsets (#2920): the shapes MediaDroyd's FsFile and its readers take - bytes decoded with
// toString(Charsets.UTF_8) and String(bytes, charset), text encoded with toByteArray, malformed UTF-8 and
// characters a charset cannot hold replaced as the JVM replaces them - and the loops of the library called
// safely on a nullable list, ?.map(::f) to a list of a supertype among them; UTF-16 and charsets as values (#3374).
// Written for this repository.
package charsets

open class Entry(val size: Int)

class Local(size: Int) : Entry(size)

private fun bytes(xs: IntArray): ByteArray {
    val result = ByteArray(xs.size)
    for (i in xs.indices) result[i] = xs[i].toByte()
    return result
}

private fun units(text: String): String {
    var result = ""
    for (c in text) result += " " + c.code.toString(16)
    return result.trim()
}

private fun hex(data: ByteArray): String {
    var result = ""
    for (b in data) result += " " + (b.toInt() and 0xFF).toString(16)
    return result.trim()
}

private fun sample(n: Int): ByteArray = when ((n % 8 + 8) % 8) {
    0 -> bytes(intArrayOf(0x68, 0xC3, 0xA9))
    1 -> bytes(intArrayOf(0xF0, 0x9F, 0x98, 0x80, n and 0x7F))
    2 -> bytes(intArrayOf(0xE0, 0xA0, n and 0xFF))
    3 -> bytes(intArrayOf(0xED, 0xA0, 0x80, 0xC0))
    4 -> bytes(intArrayOf(0xF4, 0x90, 0x80, 0x80))
    5 -> bytes(intArrayOf(0xC2))
    6 -> bytes(intArrayOf(n and 0xFF, (n shr 8) and 0xFF))
    else -> bytes(intArrayOf())
}

// A lone high surrogate, computed so that no literal holds one.
private fun lone(): String = String(charArrayOf('\uD7FF' + 1))

private fun text(n: Int): String = when ((n % 4 + 4) % 4) {
    0 -> "h\u00E9"
    1 -> "\uD83D\uDE00" + n
    2 -> "x" + lone()
    else -> "\u20AC" + (n and 0x7F)
}

fun decoded(n: Int): String = units(sample(n).toString(Charsets.UTF_8)) + " | " + units(String(sample(n)))

fun narrow(n: Int): String = units(String(sample(n), Charsets.US_ASCII)) + " | " + units(sample(n).toString(Charsets.ISO_8859_1))

fun encoded(n: Int): String =
    hex(text(n).toByteArray()) + " | " + hex(text(n).toByteArray(Charsets.US_ASCII)) + " | " + hex(text(n).encodeToByteArray()) + " | " + hex(text(n).toByteArray(Charsets.ISO_8859_1))

fun roundTrip(n: Int): Boolean = text(n).toByteArray(Charsets.UTF_8).decodeToString() == text(n).replace(lone(), "?")

// UTF-16 in its three forms, a charset held in a value and a range of bytes (#3374).
private fun wide(n: Int): ByteArray = when ((n % 6 + 6) % 6) {
    0 -> bytes(intArrayOf(0xFE, 0xFF, 0, 0x41))
    1 -> bytes(intArrayOf(0xFF, 0xFE, 0x41, 0, n and 0xFF))
    2 -> bytes(intArrayOf(0xD8, 0x3D, 0xDE, 0, 0xD8, 0))
    3 -> bytes(intArrayOf(0xDC, 0, 0, n and 0x7F))
    4 -> bytes(intArrayOf(0xD8, 0, 0, 0x41))
    else -> bytes(intArrayOf())
}

private fun charsetOf(n: Int): java.nio.charset.Charset = when ((n % 3 + 3) % 3) {
    0 -> Charsets.UTF_16
    1 -> Charsets.UTF_16BE
    else -> Charsets.UTF_16LE
}

fun wideDecoded(n: Int): String = charsetOf(n).name() + " " + units(String(wide(n), charsetOf(n)))

fun wideEncoded(n: Int): String = hex(text(n).toByteArray(charsetOf(n))) + " | " + (charsetOf(n) == Charsets.UTF_16)

fun ranged(n: Int): String = try {
    units(String(sample(n), 1, 2, Charsets.ISO_8859_1)) + " | " + units(String(sample(n), 0, 1))
} catch (e: IndexOutOfBoundsException) {
    "" + e.message
}

private fun local(size: Int): Local = Local(size)

private fun children(n: Int): List<Int>? = if (n % 3 == 0) null else listOf(n, n + 1, n * 2)

private fun entries(n: Int): List<Entry>? = children(n)?.map(::local)

fun safe(n: Int): String {
    val list = children(n)
    return "" + list?.map { it % 10 } + " " + list?.filter { it % 2 == 0 } + " " + list?.filterNot { it % 2 == 0 } + " " +
        list?.firstOrNull { it > 5 } + " " + entries(n)?.map { it.size } + " " + (entries(n)?.size ?: -1)
}
