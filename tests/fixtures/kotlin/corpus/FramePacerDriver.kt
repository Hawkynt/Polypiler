// The calls the corpus test makes of FramePacer.kt of MediaDroid (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

fun probePace(start: Long, gap: Long, queued: Int): Long {
    val pacer = FramePacer()
    var time = start
    var due = 0L
    for (i in 0 until 6) {
        pacer.arrived(time)
        due = pacer.dueAt(time + 1, queued)
        pacer.shown(due)
        time += gap and 0x1FFFFFFFL
    }
    return due
}

fun probeQueued(queued: Int): Boolean = queued >= FramePacer.MAX_QUEUED
