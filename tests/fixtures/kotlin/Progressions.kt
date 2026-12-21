// Integer progressions as values (#2552): IntRange and IntProgression as parameters and locals,
// made by .., until, ..<, downTo and step, their last element normalized by the step, looped,
// read and compared, at the ends of Int; a step that is not positive throws.
// Written for this repository.
package progressions

private fun fold(lines: IntProgression): Int {
    var s = 0
    for (line in lines) s = s * 3 + line
    return s
}

private fun edge(lines: IntProgression, bright: (Int) -> Boolean): Int {
    var start = lines.first
    var seen = 0
    for (line in lines) {
        if (bright(line)) {
            if (++seen > 1) return start
        } else {
            start = line + lines.step
        }
    }
    return -1
}

fun up(a: Int): Int = fold(0 until (a and 15)) + fold(0..(a and 7)) + fold(1 ..< (a and 7))

fun down(a: Int): Int = fold((a and 15) downTo 0) + fold(20 downTo (a and 15) step 3)

fun stepped(a: Int): Int = fold(0..(a and 31) step 4) + (0..(a and 31) step 4).last + ((a and 31) downTo 0 step 5).last

fun empty(a: Int): Boolean = (a until 3).isEmpty() || (a downTo 9).isEmpty()

fun ends(a: Int): Int = fold(Int.MAX_VALUE - (a and 3)..Int.MAX_VALUE) + fold(Int.MIN_VALUE + (a and 3) downTo Int.MIN_VALUE) + fold(a until Int.MIN_VALUE)

fun edges(a: Int): Int {
    val height = (a and 31) + 4
    val bright = { line: Int -> line % 5 == 1 }
    return edge(0 until height, bright) * 100 + edge(height - 1 downTo 0, bright)
}

fun same(a: Int): Boolean = (1..(a and 15) step 4) == (1..13 step 4) || (a..0) == (5..1)

fun stepOf(a: Int): Int = (0..9 step a).last
