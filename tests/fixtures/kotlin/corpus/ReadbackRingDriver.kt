// The calls the corpus test makes of ReadbackRing.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.engine.desktop

fun probeRing(steps: Int, shape: Int): String {
    val buffers = (shape and 3) + 1
    val ring = ReadbackRing(buffers, (shape shr 2) and 3)
    var text = ""
    for (step in 0 until 12) {
        if (((steps shr step) and 1) == 1 && ring.inFlight < buffers) {
            text += "s${ring.start()}"
        } else if (ring.inFlight > 0) {
            text += "f${ring.finish()}"
        }
        text += if (ring.mustCollect) "!" else "."
        text += "${ring.oldest ?: -1} "
        if (step == 8 && (shape and 16) != 0) ring.reset()
    }
    return text + ring.inFlight
}
