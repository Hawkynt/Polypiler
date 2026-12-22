// The calls the corpus test makes of BurnInDrift.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

fun probeDrift(time: Int, height: Int): String {
    val amplitude = BurnInDrift.amplitude(height and 4095)
    val (x, y) = BurnInDrift.offset(time.toLong() * 1000L, amplitude)
    val zero = BurnInDrift.offset(time.toLong(), 0)
    return "$amplitude/$x,$y/$zero/${BurnInDrift.period(amplitude)}"
}
