// java.nio.ByteBuffer and ByteOrder (#2726): the packing MediaDroyd's picture stage and its RPC code
// do - numbers of every width put in either order and read back, a buffer flipped, wrapped and
// limited - and the JDK's errors where a position, a limit or an index lies outside or a get or a put
// runs past the limit. Written for this repository.
package javabuffers

import java.nio.ByteBuffer
import java.nio.ByteOrder

fun pack(n: Int): String {
    val order = if ((n and 1) == 1) ByteOrder.LITTLE_ENDIAN else ByteOrder.BIG_ENDIAN
    val b = ByteBuffer.allocate(23).order(order)
    b.put(n.toByte()).putShort((n * 3).toShort()).putInt(n * 7).putLong(n.toLong() * -11L).putDouble(n / 4.0)
    b.flip()
    val back = "" + b.get() + " " + b.getShort() + " " + b.getInt() + " " + b.getLong() + " " + (b.getDouble() == n / 4.0)
    return order.toString() + " " + b.array().joinToString(",") + " " + back + " " + b.remaining()
}

fun absolute(n: Int): String {
    val b = ByteBuffer.wrap(ByteArray(8))
    b.putInt(n and 4, n).putShort(2, (n shr 8).toShort())
    return "" + b.getInt(0) + " " + b.getInt(4) + " " + b.get(3) + " " + b.position() + " " + b
}

fun bounds(n: Int): String {
    val b = ByteBuffer.allocate(8)
    return try {
        b.limit(6).position((n and 7) - 1)
        "" + b.getShort() + " " + b.position()
    } catch (e: IllegalArgumentException) {
        "iae " + e.message
    } catch (e: IndexOutOfBoundsException) {
        "ioobe"
    } catch (e: RuntimeException) {
        "underflow " + b.position()
    }
}

fun index(n: Int): String = try {
    "" + ByteBuffer.allocate(6).getInt(n % 5)
} catch (e: IndexOutOfBoundsException) {
    "ioobe"
}

fun bulk(n: Int): String {
    val b = ByteBuffer.allocate(4)
    val source = byteArrayOf(1, 2, 3, 4, 5, 6, 7)
    return try {
        b.put(source, 1, (n and 7) - 1)
        "" + b.position() + " " + b.array().joinToString(",")
    } catch (e: IndexOutOfBoundsException) {
        "ioobe"
    } catch (e: RuntimeException) {
        "overflow " + b.position()
    }
}
