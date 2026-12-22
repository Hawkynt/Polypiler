// The calls the corpus test makes of PresentQueue.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.engine.desktop

fun probeQueue(slots: Int, pattern: Int): Int {
    val queue = PresentQueue(slots)
    var result = 0
    for (i in 0 until 10) {
        when ((pattern ushr (2 * i)) and 3) {
            0 -> result = result * 7 + queue.writeSlot()
            1 -> queue.post(queue.writeSlot())
            2 -> result = result * 7 + (queue.take() ?: 6)
            else -> result += queue.shown ?: -1
        }
    }
    return result
}
