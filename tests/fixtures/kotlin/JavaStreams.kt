// java.io byte streams (#2745): the reads MediaDroyd's FsFile and SeekableFile make of a stream - a
// byte at a time to the end, a range into a buffer, the rest, a run of n, a skip - and the writes into
// a growing buffer, with the JDK's errors where a range lies outside the array. The streams are over
// arrays, so no call touches the file system and the recording holds on any machine. Written for this
// repository.
package javastreams

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.io.OutputStream

fun data(n: Int): ByteArray = ByteArray(n and 15) { (it * 37 - n).toByte() }

fun bytes(n: Int): String {
    val input = ByteArrayInputStream(data(n))
    var text = ""
    var b = input.read()
    while (b >= 0) {
        text += "" + b + ","
        b = input.read()
    }
    return text + input.read() + " " + input.available()
}

fun ranges(n: Int): String {
    val input: InputStream = ByteArrayInputStream(data(n))
    val buffer = ByteArray(4)
    var text = ""
    while (true) {
        val count = input.read(buffer, 1, 3)
        text += "" + count + ":" + buffer.joinToString(",") + " "
        if (count < 0) break
    }
    return text + input.read(buffer, 0, 0)
}

fun rest(n: Int): String {
    val input = ByteArrayInputStream(data(n), 1, n and 7)
    val first = input.readNBytes(2)
    val skipped = input.skip((n % 5).toLong())
    val all = input.readBytes()
    return first.joinToString(",") + " " + skipped + " " + all.joinToString(",") + " " + input.available()
}

fun bounds(n: Int): String {
    val input = ByteArrayInputStream(data(5))
    return try {
        "" + input.read(ByteArray(4), n % 6 - 1, 2)
    } catch (e: IndexOutOfBoundsException) {
        "ioobe " + e.message
    }
}

fun written(n: Int): String {
    val output = ByteArrayOutputStream()
    output.use { out: OutputStream ->
        for (i in 0 until (n and 7)) out.write(i * 70 - n)
        out.write(data(n), (n and 15) / 4, (n and 15) / 2)
        out.write(byteArrayOf(9, 8))
        out.flush()
    }
    return "" + output.size() + " " + output.toByteArray().joinToString(",")
}

fun overflow(n: Int): String {
    val output = ByteArrayOutputStream(1)
    return try {
        output.write(ByteArray(3), 1, n % 4)
        "" + output.size()
    } catch (e: IndexOutOfBoundsException) {
        "ioobe " + e.message
    }
}

fun copied(n: Int): String {
    val output = ByteArrayOutputStream()
    ByteArrayInputStream(data(n)).use { input ->
        val buffer = ByteArray(3)
        var count = input.read(buffer)
        while (count > 0) {
            output.write(buffer, 0, count)
            count = input.read(buffer)
        }
    }
    return "" + output.toByteArray().contentEquals(data(n)) + " " + output.size()
}
