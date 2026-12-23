// The calls the corpus test makes of PlaybackState.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.engine

fun probeState(index: Int): String {
    val state = PlaybackState.entries[index and 3]
    return state.name + state.ordinal + (state > PlaybackState.BUFFERING) + PlaybackState.valueOf(state.name).ordinal
}
