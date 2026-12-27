// The calls the corpus test makes of VideoOutput.kt of MediaDroyd (tooling/corpus/corpus.yaml,
// mediadroid.kotlin.player), compiled together with it: classes that implement the marker interface
// and type tests against it. Written for this repository.
package com.hawkynt.mediadroyd.engine

private class Window(val width: Int) : VideoOutput

private class Headless(val frames: Int)

private fun outputOf(kind: Int): VideoOutput? = if (kind % 3 == 0) null else Window(kind)

fun probeOutput(kind: Int): String {
    val output = outputOf(kind)
    val tested = output is Window
    val window = output as? Window
    val headless = Headless(kind)
    return "$tested ${window?.width ?: -1} ${headless.frames}"
}
