// Properties whose initializer is not static (#2579): an instance of a class of the file, of an object
// and of a companion, a table an object fills by a loop, properties that read them, and a static one
// beside them, initialized in source order by the module's initializer. The shapes of MediaDroyd's
// AbLoop.OFF, Deband's Defaults and Teletext's Hamming table. Each public function answers the same
// whether the state of the file is fresh or left by earlier calls. Written for this repository.
package moduleinit

data class Span(val start: Long, val end: Long) {
    val length: Long get() = end - start

    companion object {
        val OFF = Span(-1, -1)
    }
}

class Settings(val strength: Int, val threshold: Int) {
    fun scaled(by: Int): Int = strength * by + threshold
}

val DEFAULTS = Settings(3, 40)

private val DEFAULT_SCALED = DEFAULTS.scaled(10)

private const val LIMIT = 100

object Hamming {
    private val codes = IntArray(16) { value ->
        val d1 = value and 1
        val d2 = (value shr 1) and 1
        val d3 = (value shr 2) and 1
        val d4 = (value shr 3) and 1
        val p1 = 1 xor d1 xor d3 xor d4
        val p2 = 1 xor d1 xor d2 xor d4
        val p3 = 1 xor d1 xor d2 xor d3
        val p4 = 1 xor p1 xor d1 xor p2 xor d2 xor p3 xor d3 xor d4
        p1 or (d1 shl 1) or (p2 shl 2) or (d2 shl 3) or (p3 shl 4) or (d3 shl 5) or (p4 shl 6) or (d4 shl 7)
    }

    val first = Settings(codes[1], codes[2])

    fun code(nibble: Int): Int = codes[nibble and 15]
}

fun span(a: Int): Long = if (a < 0) Span.OFF.length + Span.OFF.start else Span(a.toLong(), a.toLong() * 3).length

fun defaults(a: Int): Int = DEFAULTS.scaled(a and 0xff) + DEFAULT_SCALED + LIMIT

fun hamming(a: Int): Int = Hamming.code(a) * 1000 + Hamming.first.scaled(1)
