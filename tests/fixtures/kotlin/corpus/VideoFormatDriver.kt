// The calls the corpus test makes of VideoFormat.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.engine

fun probeFormat(width: Int, height: Int, transfer: Int, depth: Int): Int {
    val one = VideoFormat(width, height, transfer = VideoFormat.Transfer.entries[transfer and 1 + (transfer ushr 1 and 1)])
    val two = one.copy(bitDepth = depth)
    var result = one.bitDepth * 1000 + two.bitDepth + one.transfer.ordinal * 100000
    if (one == two) result += 10000000
    if (one == VideoFormat(width, height, 1f, 0f, one.transfer, 8)) result += 20000000
    if (one.copy(pixelAspect = Float.NaN) == one.copy(pixelAspect = Float.NaN)) result += 40000000
    return result
}
