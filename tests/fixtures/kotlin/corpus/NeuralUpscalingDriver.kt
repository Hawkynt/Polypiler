// The calls the corpus test makes of NeuralUpscaling.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

fun probeTiles(width: Int, height: Int): String {
    val tiles = NeuralUpscaling.tiles(width and 511, height and 255)
    if (tiles.isEmpty()) return "none/" + NeuralUpscaling.fastEnough(width.toDouble())
    val last = tiles.last()
    return "${tiles.size}/${tiles[0]}/${last.coreWidth}x${last.coreHeight}/${NeuralUpscaling.fastEnough(height / 10.0)}"
}
