// Extension functions and properties (#2368): extensions of the file's classes, of an interface, of
// an enum and of the library's String, Int and List, one with a nullable receiver, an extension
// property, extensions declared in an object, an extension calling another and a member through the
// implicit receiver, and a default argument. Written for this repository.
package extensions

class Span(val start: Int, val end: Int) {
    fun length(): Int = end - start
}

interface Named {
    val name: String
}

class Item(override val name: String, val weight: Int) : Named

enum class Side { LEFT, RIGHT }

private fun Span.mid(): Int = (start + end) / 2

private fun Span.shifted(by: Int = 1): Span = Span(start + by, end + by)

private fun Span.describe(): String = "[$start..$end] mid ${mid()} length ${length()}"

private val Span.isEmpty: Boolean get() = start >= end

private fun Span?.startOr(fallback: Int): Int = this?.start ?: fallback

private fun Named.tag(): String = "<$name>"

private fun Side.flipped(): Side = if (this == Side.LEFT) Side.RIGHT else Side.LEFT

private fun String.initials(): String = substring(0, 1) + substring(length - 1)

private val String.half: Int get() = length / 2

private fun Int.squared(): Int = this * this

private fun Int.clamped(low: Int, high: Int): Int = coerceIn(low, high)

private fun List<Int>.total(): Int = sumOf { it }

private fun String?.orBlank(): String = this ?: ""

object Ranges {
    private const val PAD = 100

    private fun Span.padded(): Span = Span(start - PAD, end + PAD)

    private val Span.width: Int get() = end - start

    fun widen(span: Span): Int = span.padded().width
}

fun spans(index: Int): String {
    val span = Span(index, index * 3)
    val moved = span.shifted(index).shifted()
    return "${span.describe()} | ${moved.describe()} | ${span.isEmpty} ${Ranges.widen(span)}"
}

fun receivers(index: Int): String {
    val maybe: Span? = if (index % 2 == 0) Span(index, 0) else null
    val text: String? = if (index > 0) "k$index" else null
    val item: Named = Item("box", index)
    val side = if (index < 0) Side.LEFT else Side.RIGHT
    return "${maybe.startOr(-1)} ${text.orBlank()}|${item.tag()} ${side.flipped()}"
}

fun library(index: Int): String {
    val word = "w$index"
    return "${word.initials()} ${word.half} ${index.squared()} ${index.clamped(-5, 5)} ${listOf(index, 1, 2).total()}"
}
