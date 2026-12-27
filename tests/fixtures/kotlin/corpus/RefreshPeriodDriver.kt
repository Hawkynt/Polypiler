// The calls the corpus test makes of RefreshPeriod.kt of MediaDroid (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

fun probeRefresh(start: Long, gap: Long, frames: Int): Long {
    val period = RefreshPeriod()
    var time = start
    repeat(frames and 15) {
        period.refreshed(time)
        period.askedAgain()
        time += 16_000_000L + gap % 8_000_000L
    }
    return period.periodNs
}

fun probeInitial(initialNs: Long, gap: Long): Long {
    val period = RefreshPeriod(initialNs)
    period.askedAgain()
    period.refreshed(gap)
    period.refreshed(gap * 2)
    period.askedAgain()
    period.refreshed(gap * 3)
    return period.periodNs
}
