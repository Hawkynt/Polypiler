// The calls the corpus test makes of LoadBudget.kt of MediaDroid (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

fun probeTarget(heapBytes: Long): Long = LoadBudget.targetBytes(heapBytes)

fun probeBounds(scale: Int): Long = (LoadBudget.MAX_BYTES - LoadBudget.MIN_BYTES) / 1024 * scale
