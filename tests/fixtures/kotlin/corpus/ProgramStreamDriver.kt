// The calls the corpus test makes of ProgramStream.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.player

private val PACK = byteArrayOf(0x00, 0x00, 0x01, 0xBA.toByte())

fun probePack(length: Int, change: Int): Boolean {
    val header = ByteArray(length and 7) { if (it == (change and 7)) (change shr 3).toByte() else PACK[it % 4] }
    return ProgramStream.opensWithPack(header)
}
