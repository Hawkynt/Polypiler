// The calls the corpus test makes of FrameStep.kt of MediaDroid (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

fun probeTarget(positionMs: Long, fps: Float, forward: Boolean, durationMs: Long): Long = FrameStep.target(positionMs, fps, forward, durationMs)

fun probeStep(positionMs: Int, forward: Boolean): Long = FrameStep.target(positionMs.toLong(), 23.976f, forward, 0L)

fun probeWalk(start: Int, steps: Int): Long {
    var position = start.toLong() and 0xFFFFFFL
    repeat(steps and 15) { position = FrameStep.target(position, FrameStep.FALLBACK_FPS, true, 1_000_000L) }
    return position
}
