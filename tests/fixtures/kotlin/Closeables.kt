// AutoCloseable and use (#2588): a class and an interface extending AutoCloseable, an object
// implementing it, and use closing its resource on every way out of the block - its end, a return
// from the function, a continue of the loop around it, an exception - with an exception of close()
// suppressed where the block threw. The shapes of MediaDroyd's SeekableFile, AudioSink and RpcClient.
// Each public function answers the same whether the state of the file is fresh or left by earlier
// calls. Written for this repository.
package closeables

private var log = 0

class Reader(private val failOnClose: Boolean) : AutoCloseable {
    private var open = true

    fun read(a: Int): Int {
        if (!open) throw IllegalStateException("closed")
        log = log * 10 + 1
        if (a < 0) throw IllegalStateException("read")
        return a * 2
    }

    override fun close() {
        open = false
        log = log * 10 + 2
        if (failOnClose) throw IllegalArgumentException("close")
    }
}

interface Sink : AutoCloseable {
    fun put(v: Int)
}

private class Adder : Sink {
    var total = 0

    override fun put(v: Int) {
        total += v
    }

    override fun close() {
        log = log * 10 + 3
    }
}

private object Quiet : AutoCloseable {
    var closes = 0

    override fun close() {
        closes++
    }
}

fun reads(a: Int): Int {
    log = 0
    val value = Reader(false).use { it.read(a and 0xff) }
    return value * 1000 + log
}

private fun early(a: Int): Int {
    Reader(false).use { r ->
        if (a and 1 == 1) return r.read(a and 0xf)
    }
    return -1
}

fun returns(a: Int): Int {
    log = 0
    return early(a) * 1000 + log
}

fun loops(a: Int): Int {
    log = 0
    var sum = 0
    for (i in 0 until (a and 3) + 1) {
        Reader(false).use { r ->
            if (i == 1) continue
            sum += r.read(i)
        }
    }
    return sum * 100000 + log
}

fun throws(a: Int): Int {
    log = 0
    val value = if (a and 1 == 0) -1 else a and 0xf
    return try {
        Reader(a and 2 == 2).use { it.read(value) }
    } catch (e: IllegalStateException) {
        -10000 - log
    } catch (e: IllegalArgumentException) {
        -20000 - log
    }
}

fun sinks(a: Int): Int {
    log = 0
    val adder = Adder()
    val sink: Sink = adder
    sink.use {
        it.put(a and 0xff)
        it.put(1)
    }
    return adder.total * 10 + log
}

fun quiet(a: Int): Int {
    Quiet.closes = 0
    val c: AutoCloseable = Quiet
    c.close()
    return Quiet.use { a and 0xff } * 10 + Quiet.closes
}
