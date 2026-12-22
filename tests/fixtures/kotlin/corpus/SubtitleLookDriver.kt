// The calls the corpus test makes of SubtitleLook.kt of MediaDroid (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

private fun look(delay: Int, size: Int, raised: Boolean): SubtitleLook =
    SubtitleLook(delay, SubtitleLook.Size.entries[size and 3], raised, size < 0)

fun probeNudge(delay: Int, steps: Int): Int = look(delay, 1, false).nudgeDelay(steps).delayMs

fun probeText(size: Int, raised: Boolean): Float = look(0, size, raised).textSizeFraction + look(0, size, raised).bottomPaddingFraction

fun probeLabel(size: Int): String = look(0, size, false).size.label + "/" + look(0, size, false).size.name

fun probeEquals(delay: Int, size: Int, steps: Int): Int {
    val one = look(delay, size, true)
    var result = 0
    if (one == look(delay, size, true)) result += 1
    if (one == one.nudgeDelay(steps)) result += 2
    if (one.copy(box = !one.box) != one) result += 4
    if (SubtitleLook() == SubtitleLook(size = SubtitleLook.Size.NORMAL)) result += 8
    return result
}
