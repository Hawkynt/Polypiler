// The messages, the exception classes and the bits the driver checks of MediaDroyd found to differ
// from kotlinc: coerceIn with bounds out of order (#2721). Written for this repository.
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
