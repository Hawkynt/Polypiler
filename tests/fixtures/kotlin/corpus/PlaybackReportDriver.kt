// The calls the corpus test makes of PlaybackReport.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it. Written for this repository.
package com.hawkynt.mediadroyd.engine

fun probeReport(index: Int): String {
    val inputs = List2(index)
    val report = PlaybackReport(
        tags = PlaybackReport.FileTags(title = "t$index", year = if (index > 0) index else null),
        inputs = inputs,
        video = if (index % 2 == 0) PlaybackReport.Video(width = index, height = 2) else null,
        player = "p",
    )
    val again = PlaybackReport(PlaybackReport.FileTags(title = "t$index", year = if (index > 0) index else null), List2(index),
        if (index % 2 == 0) PlaybackReport.Video(width = index, height = 2) else null, null, null, "p")
    val format = TrackFormat(width = index, frameRate = 0f)
    return "${report.inputs.size}/${report == again}/${report.tags.year}/${report.video?.width}/${report.audio == null}/${format.width}/${format == TrackFormat(width = index)}"
}

private fun List2(index: Int): List<PlaybackReport.Input> {
    val list = ArrayList<PlaybackReport.Input>()
    for (i in 0 until (index and 3)) list.add(PlaybackReport.Input("in$i", if (i == 1) "mkv" else null))
    return list
}
