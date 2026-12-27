// The calls the corpus test makes of BlendTimeline.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

fun probeBlend(step: Int, extra: Int): Long {
    val timeline = BlendTimeline()
    timeline.extraFrames = extra and 3
    val steady = LongArray(4)
    var at = 1_000_000_000L
    var result = 0L
    for (i in 0 until 4) {
        at += 16_000_000L + (step % 1000) * 1000L * i
        steady[i] = timeline.arrived(at)
        result = result * 31 + steady[i] % 1_000_003
    }
    val (index, fraction) = timeline.position(at + step, steady)
    return result * 7 + index * 1000 + (fraction * 1000).toInt() + timeline.delayNs % 9973
}
