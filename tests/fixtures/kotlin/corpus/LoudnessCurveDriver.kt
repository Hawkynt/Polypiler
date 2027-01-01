// The calls the corpus test makes of LoudnessCurve.kt of MediaDroid (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

fun probeFactor(db: Float): Float = LoudnessCurve.factorFor(db)

fun probeApply(sample: Short, factor: Float): Short = LoudnessCurve.apply(sample, factor)

fun probeApplyDb(sample: Int, db: Int): Int = LoudnessCurve.apply(sample.toShort(), LoudnessCurve.factorFor((db % 60).toFloat())).toInt()
