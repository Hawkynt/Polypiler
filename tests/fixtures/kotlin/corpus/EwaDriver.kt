// The calls the corpus test makes of Ewa.kt of MediaDroid (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. The values are rounded to nine decimals,
// as the JVM's and .NET's cosine and square root may differ in the last place. Written for this
// repository.
package com.hawkynt.mediadroyd.player

import kotlin.math.roundToLong

private fun nine(x: Double): Long = (x * 1e9).roundToLong()

fun probeWeight(distance: Double): Long = nine(Ewa.weight(distance))

fun probeWeightAt(tenths: Int): Long = nine(Ewa.weight(tenths / 10.0))

fun probeRadius(): Long = nine(Ewa.RADIUS)

fun probeTable(size: Int): Long {
    var sum = 0.0
    for (value in Ewa.table(size and 63)) sum += value
    return nine(sum)
}
