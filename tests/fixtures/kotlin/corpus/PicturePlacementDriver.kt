// The calls the corpus test makes of PicturePlacement.kt of MediaDroid (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

fun probeShown(window: Int, shown: Int, image: Int, drift: Int): Int {
    val width = (window and 0xFFF) + 1
    val height = ((window ushr 12) and 0xFFF) + 1
    val r = PicturePlacement.shown(width, height, shown and 0x7FF, (shown ushr 11) and 0x7FF, (image and 0xFFF) + 1, ((image ushr 12) and 0xFFF) + 1, drift % 17, drift % 13)
    return ((r[0] * 31 + r[1]) * 31 + r[2]) * 31 + r[3]
}

fun probeOverlay(x: Int, size: Int, insets: Int, scale: Double): Int {
    val overlay = PicturePlacement.overlay(x, x / 3, size and 0xFFFF, size ushr 16, insets and 0xFF, (insets ushr 8) and 0xFF, (insets ushr 16) and 0xFF, insets ushr 24, scale)
    val same = PicturePlacement.overlay(x, x / 3, size and 0xFFFF, size ushr 16, insets and 0xFF, (insets ushr 8) and 0xFF, (insets ushr 16) and 0xFF, insets ushr 24, scale)
    val (left, top, width, height) = overlay
    var result = (left * 7 + top) * 7 + width * 3 + height + overlay.pixelWidth * 5 + overlay.pixelHeight
    if (overlay.isEmpty) result += 1000
    if (overlay == same) result += 2000
    if (overlay != same.copy(pixelWidth = overlay.pixelWidth + 1)) result += 4000
    return result
}
