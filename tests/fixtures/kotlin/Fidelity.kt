// The messages, the exception classes and the bits the driver checks of MediaDroyd found to differ
// from kotlinc: coerceIn with bounds out of order (#2721), a negative array size (#2722), enum properties
// the file never reads (#2723), the bits of a NaN (#2724). Written for this repository.
package fidelity

class Bounds(val low: Int, val high: Int) {
    fun clamp(x: Int): Int = x.coerceIn(low, high)
}

fun coerced(a: Int, b: Int): String =
    try {
        "ok " + Bounds(a, b).clamp(5)
    } catch (e: IllegalArgumentException) {
        "IAE " + e.message
    }

fun coercedWide(a: Int): String {
    val low = a.toLong() * 3
    return try {
        "ok " + 7L.coerceIn(low, low - (a and 1))
    } catch (e: IllegalArgumentException) {
        "IAE " + e.message
    }
}

fun coercedSmall(a: Int): String {
    val low = (a and 127).toByte()
    val high = (a shr 3).toByte()
    return try {
        "ok " + 9.toByte().coerceIn(low, high)
    } catch (e: IllegalArgumentException) {
        "IAE " + e.message
    }
}

fun coercedUnsigned(a: Int): String =
    try {
        "ok " + 5u.coerceIn(a.toUInt(), 4u)
    } catch (e: IllegalArgumentException) {
        "IAE " + e.message
    }

fun sized(a: Int): String =
    try {
        "ok " + IntArray(a shr 28).size + " " + arrayOfNulls<String>(a shr 29).size
    } catch (e: ArithmeticException) {
        "arithmetic"
    } catch (e: NegativeArraySizeException) {
        "negative size"
    }

fun sizedOrDivided(a: Int, b: Int): String =
    try {
        "ok " + Array(a shr 30) { b / (b and 1) }.size
    } catch (e: NegativeArraySizeException) {
        "negative size"
    } catch (e: ArithmeticException) {
        "arithmetic"
    } catch (e: RuntimeException) {
        "runtime"
    }

enum class Pattern(val label: String, val hint: Int) {
    LEVELS("Black and white", -1837082387),
    GREYS("Grey steps", 83013095),
}

fun pattern(a: Int): String = Pattern.entries[a and 1].name + " " + Pattern.entries[a and 1].ordinal

fun nanBits(a: Int): String =
    "" + Float.NaN.toRawBits() + " " + Double.NaN.toRawBits() + " " + "NaN".toFloatOrNull()?.toRawBits() + " " +
        Float.fromBits(a).toBits() + " " + Double.fromBits(a.toLong() shl 32).toBits()
