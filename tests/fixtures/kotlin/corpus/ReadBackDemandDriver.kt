// The calls the corpus test makes of ReadBackDemand.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

fun probeDemand(every: Long, start: Long, step: Long, pattern: Int): Int {
    val demand = ReadBackDemand(every and 0xFFFFL)
    var now = start and 0xFFFFFFL
    var result = 0
    for (i in 0 until 12) {
        if ((pattern ushr i) and 1 == 1) demand.askSnapshot()
        val wanted = demand.wanted(now, (pattern ushr (i + 12)) and 1 == 0)
        result = result * 3 + (if (wanted.snapshot) 1 else 0) + (if (wanted.histogram) 1 else 0)
        if (wanted.any) result += 1
        if (wanted == ReadBackDemand.Wanted(wanted.snapshot, wanted.histogram)) result += 1
        now += step and 0xFFFL
    }
    return result
}
