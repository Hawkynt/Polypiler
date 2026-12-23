// The members of String that map case, compare ignoring case, trim given characters, read numbers
// and split (#2692): lowercase and uppercase over ASCII and beyond it, with the final sigma; equals,
// startsWith and endsWith with ignoreCase; trim, trimStart and trimEnd of characters; isNullOrEmpty,
// isNullOrBlank, ifEmpty and ifBlank; toIntOrNull, toLongOrNull, toFloatOrNull, toDoubleOrNull and the
// forms that throw; split of a character, a string and several characters. The shapes of MediaFiles,
// AssFonts, StorageVolumes, ReplayGain and AgeRating. Written for this repository.
package textmembers

private val words = listOf("", "Hello", "WORLD", "straße", "ΣΑΣ ΟΔΟΣ", "İstanbul", "ǅemal", "ﬁne", "Ärger", "abc123", "ᾀᾳ", "mixed Case 7", "Σ", "AΣ", "AΣ.")

private val cased = listOf("hello", "HELLO", "hELLo", "İ", "i", "I", "ı", "ᾀ", "ᾈ", "ß", "SS", "ǅ", "ǆ", "Ǆ", "", "σ", "Σ", "ς", "help", "K", "k", "\u212A")

private val numbers = listOf("12", "+12", "-0", "", "-", "+", "2147483647", "2147483648", "-2147483648", "-2147483649", " 1", "1 ", "١٢", "１２", "99999999999999999999",
    "0x10", "1_0", "ff", "FF", "-7f", "z", "Ｆ", "9223372036854775807", "9223372036854775808", "-9223372036854775808", "007")

private val decimals = listOf("1.5", " 1.5 ", "1e3", "1E-3", ".5", "5.", "1.5f", "1.5d", "1.5F", "NaN", "-Infinity", "+Infinity", "Infinity ", "inf", "nan", "", "1,5",
    "1e", "e5", "-.5e+2", "3.4028236e38", "1e-50", "١٢", "\t2\n", "1.5ff", "+", ".", "1__0", "0.1", "1e400", "1.0000000000000002", " 7 ", "2.5D", "-0", "+NaN", "  ", "1e-400", "123456789012345678901234567890", " x ", "\u00A01")

private val paths = listOf("", "/", "//a/b//", "a", "00120", "x.-", "aaa", "-.-", ". a .", "/x/", "0.500")

// The bits of a number, a NaN as its name: the bits of a NaN constant are the target's own.
private fun single(v: Float?): String = if (v == null) "null" else if (v.isNaN()) "NaN" else "" + v.toRawBits()

private fun double(v: Double?): String = if (v == null) "null" else if (v.isNaN()) "NaN" else "" + v.toRawBits()

private fun word(k: Int): String = words[k.mod(words.size)]

fun lowered(k: Int): String = "<" + word(k).lowercase() + ">"

fun uppered(k: Int): String = "<" + word(k).uppercase() + ">"

fun asciiCase(k: Int): String = ("Abc-" + k + "-XyZ").lowercase() + ("Abc-" + k + "-XyZ").uppercase()

fun sameIgnoringCase(a: Int, b: Int): Boolean = cased[a.mod(cased.size)].equals(cased[b.mod(cased.size)], ignoreCase = true)

fun sameByFlag(a: Int, b: Int): Boolean = cased[a.mod(cased.size)].equals(cased[b.mod(cased.size)], a > b)

fun sameExactly(a: Int, b: Int): Boolean = cased[a.mod(cased.size)].equals(cased[b.mod(cased.size)], ignoreCase = false)

fun prefixed(a: Int, b: Int): String {
    val text = word(a) + cased[b.mod(cased.size)]
    val part = cased[b.mod(cased.size)]
    return "" + text.startsWith(part, ignoreCase = true) + text.endsWith(part, ignoreCase = true) + word(a).startsWith(part, true) + word(a).endsWith(part, true)
}

// A name of a file as MediaFiles holds one: its extension compared ignoring case.
private class Named(val name: String) {
    fun isVideo(): Boolean = name.substringAfterLast('.', "").lowercase() in listOf("mkv", "mp4")
}

fun charEnds(k: Int): String = "" + word(k).startsWith('H') + word(k).endsWith('o') + word(k).endsWith('7') + Named("a." + word(k) + ".MKV").isVideo()

fun trimmed(k: Int): String {
    val p = paths[k.mod(paths.size)]
    return "[" + p.trimEnd('/') + "][" + p.trim('/') + "][" + p.trimStart('0') + "][" + p.trimEnd('.', '-') + "][" + p.trim('a') + "][" + p.trim(' ', '.') + "][" + p.trimEnd('0').trimEnd('.') + "]"
}

fun emptiness(k: Int): String {
    val text: String? = if (k < 0) null else listOf("", " ", " \t", "a", " a ")[k.mod(5)]
    val plain = word(k)
    return "" + text.isNullOrEmpty() + text.isNullOrBlank() + plain.isNullOrEmpty() + plain.isNullOrBlank()
}

fun fallback(k: Int): String {
    var runs = 0
    val text = listOf("", " ", "x")[k.mod(3)]
    val empty = text.ifEmpty { runs++; "E" }
    val blank = text.ifBlank { runs += 10; "B" }
    val none = text.ifEmpty { null }
    return "[$empty][$blank][$none]$runs"
}

fun integer(k: Int): String {
    val t = numbers[k.mod(numbers.size)]
    return "" + t.toIntOrNull() + "," + t.toIntOrNull(16) + "," + t.toLongOrNull() + "," + t.toLongOrNull(36)
}

fun radixed(k: Int): String = try {
    "" + "11".toIntOrNull(k)
} catch (e: IllegalArgumentException) {
    "IAE:" + e.message
}

fun integerOrThrow(k: Int): String {
    val t = numbers[k.mod(numbers.size)]
    val decimal = try { "" + t.toInt() } catch (e: NumberFormatException) { "NFE:" + e.message }
    val hex = try { "" + t.toInt(16) } catch (e: NumberFormatException) { "NFE:" + e.message }
    val long = try { "" + t.toLong() } catch (e: NumberFormatException) { "NFE:" + e.message }
    return "$decimal|$hex|$long"
}

fun floating(k: Int): String {
    val t = decimals[k.mod(decimals.size)]
    return single(t.toFloatOrNull()) + "," + double(t.toDoubleOrNull())
}

fun floatingOrThrow(k: Int): String {
    val t = decimals[k.mod(decimals.size)]
    val single = try { single(t.toFloat()) } catch (e: NumberFormatException) { "NFE:" + e.message }
    val double = try { double(t.toDouble()) } catch (e: NumberFormatException) { "NFE:" + e.message }
    return "$single|$double"
}

fun split(k: Int): String {
    val t = listOf("a,b,,c,", "", ",", "abc", "a b\tc", "a::b::", "::")[k.mod(7)]
    val empty = if (k > 100) "" else "::"
    return "" + t.split(',') + t.split("::") + t.split(empty) + t.split(' ', '\t') + t.split(",").size + t.split(':').map { it.length }
}

fun splitEmpty(k: Int): String = "" + listOf("", "a", "ab")[k.mod(3)].split("")
