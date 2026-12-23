// The calls the corpus test makes of PlayStart.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.library

fun probePlayStart(asked: Int, seen: Int): Int {
    val queue = listOf("a", "b", "c", "d", "e")
    val path = when (asked and 7) {
        0 -> null
        1 -> "c"
        2 -> "x"
        3 -> "a"
        else -> "e"
    }
    return PlayStart.indexOf(queue, path, { queue.indexOf(it) < (seen and 7) }, { it == "d" && seen > 0 })
}
