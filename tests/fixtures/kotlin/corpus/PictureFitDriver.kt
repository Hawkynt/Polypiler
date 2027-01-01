// The calls the corpus test makes of PictureFit.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

fun probeFit(width: Int, height: Int): String {
    var text = ""
    for (fit in PictureFit.entries) {
        val (w, h) = PictureLayout.size(fit, (width and 15) / 9f, width and 4095, height and 4095)
        text += "${fit.label}=$w,$h "
    }
    return text + (PictureLayout.panorama(width / 7f, height / 5f) * 1000).toInt() + " " + (Panorama.source(0.25, 1.0 + (width and 7) / 8.0) * 1e6).toLong() + " " + (Panorama.stretchAt(0.75, 1.5) * 1000).toInt()
}
