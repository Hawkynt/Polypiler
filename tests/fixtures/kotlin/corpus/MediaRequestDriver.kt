// The calls the corpus test makes of MediaRequest.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.engine

fun probeRequest(index: Int): String {
    val subtitle = MediaRequest.SubtitleFile("s$index.srt", if (index > 0) "text/srt" else null, null, "L", index % 2 == 0)
    val request = MediaRequest("p$index", listOf(subtitle), listOf("a", "b$index"), index.toLong(), "de")
    val plain = MediaRequest("p$index")
    val same = request == request.copy(audio = listOf("a", "b$index")) && request != plain
    return "${request.subtitles.size}/${request.audio}/${plain.subtitles.isEmpty()}/${plain.startMs}/$same/${request.subtitles[0].mimeType}"
}
