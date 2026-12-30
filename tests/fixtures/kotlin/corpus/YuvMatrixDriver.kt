// The calls the corpus test makes of YuvMatrix.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

fun probeMatrix(index: Int, kind: Int, element: Int): Float {
    val matrix = YuvMatrix.entries[index and 1 + (index ushr 1 and 1)]
    val values = when (kind and 3) {
        0 -> matrix.toRgb()
        1 -> matrix.toRgbTenBit()
        else -> matrix.toRgbFull()
    }
    return values[element and 7] + values.size
}

fun probeOf(signalled: Int, height: Int): Int {
    val given: YuvMatrix? = if (signalled < 0) null else YuvMatrix.entries[signalled % 3]
    return YuvMatrix.of(given, height).ordinal * 10 + YuvMatrix.SD_HEIGHT % 7
}
