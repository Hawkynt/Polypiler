// String(CharArray) and Character.toChars (#2703): the string of an array of code units, whole or a
// range of it, the code units of a code point and the exception of no code point; the distance of a
// Char parameter and of a string's element in a lambda to another; Languages's flag of a country, of a class.
// Written for this repository.
package stringsofchars

const val REGIONAL_INDICATOR_A = 0x1F1E6

private fun units(s: String): String {
    var text = "" + s.length
    for (c in s) text += " " + c.code
    return text
}

class Country(private val code: String) {
    fun flag(): String = code.map { String(Character.toChars(REGIONAL_INDICATOR_A + (it - 'A'))) }.joinToString("")
}

private fun offset(c: Char): Int = c - 'A'

private fun shifted(c: Char): Char = c + 2

fun flags(n: Int): String {
    val first = 'A' + (n and 15)
    val second = 'A' + ((n shr 4) and 15)
    val f = Country("" + first + second).flag()
    return "<" + units(f) + " " + offset(first) + " " + shifted(second) + ">"
}

fun codePoint(n: Int): String {
    val samples = intArrayOf(n, n and 0xFFFF, (n and 0xFFFFF) + 0x10000, n shr 8)
    var text = ""
    for (cp in samples) {
        text += try {
            units(String(Character.toChars(cp)))
        } catch (e: IllegalArgumentException) {
            e.message ?: "no message"
        }
        text += ";"
    }
    return "<" + text + ">"
}

fun ranges(n: Int): String {
    val chars = CharArray(6) { 'a' + it + (n and 7) }
    val start = (n and 3)
    val length = (n shr 2) and 1
    return "<" + String(chars) + " " + String(chars, start, length + 1) + " [" + String(chars, 6, 0) + "] " + String(CharArray(0)).length + ">"
}

fun distances(n: Int): String {
    val word = "hello"
    val shifted = word.map { it - 'a' + (n and 3) }
    return "<" + shifted + " " + word.mapIndexed { i, c -> c - 'a' - i } + ">"
}
