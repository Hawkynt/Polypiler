// The calls the corpus test makes of WallMode.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.library

fun probeWall(index: Int): String {
    val mode = WallMode.entries[(index and 0x7FFFFFFF) % 3]
    return mode.label + "/" + mode + "/" + WallMode.values().size
}
