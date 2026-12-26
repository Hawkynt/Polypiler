// java.util.zip.Inflater as the JDK has it over zlib (ADR 1002, #3512): a resumable inflate that takes its
// input in chunks and writes into the caller's buffer. It consumes input bits only as it needs them, so
// needsInput() and the bytes left after the stream are those of the JDK, and it throws DataFormatException
// with zlib's messages on the call that reaches the error. Converted from puff.c (Mark Adler, zlib
// licence, THIRD-PARTY-NOTICE.Puff.txt): its canonical Huffman decoding and code construction. The
// order of the states, the checks and the messages follow zlib's inflate.c and inftrees.c.
package polypiler.runtime.java.util.zip

class Inflater(private val nowrap: Boolean = false) {

    private var input = ByteArray(0)
    private var position = 0
    private var limit = 0
    private var closed = false

    private var mode = if (nowrap) TYPE else HEADER
    private var message = ""
    private var hold = 0
    private var bits = 0
    private var last = false

    // A count of bytes of a field read a byte at a time (the header's dictionary id, a stored block's
    // lengths, the trailer) and the value read so far.
    private var fieldBytes = 0
    private var field = 0L

    private var length = 0
    private var distance = 0
    private var extra = 0

    private val window = ByteArray(32768)
    private var total = 0L
    private var adlerA = 1
    private var adlerB = 0

    private val lengthCount = IntArray(16)
    private val lengthSymbol = IntArray(288)
    private var lengthMax = 0
    private val distanceCount = IntArray(16)
    private val distanceSymbol = IntArray(32)
    private var distanceMax = 0
    private val lengths = IntArray(320)
    private var literals = 0
    private var distances = 0
    private var codes = 0
    private var have = 0
    private var repeat = -1

    fun setInput(bytes: ByteArray) {
        this.setInput(bytes, 0, bytes.size)
    }

    fun setInput(bytes: ByteArray, offset: Int, count: Int) {
        if (offset < 0 || count < 0 || offset > bytes.size - count)
            throw IndexOutOfBoundsException("Range [$offset, $offset + $count) out of bounds for length ${bytes.size}")
        this.input = bytes
        this.position = offset
        this.limit = offset + count
    }

    fun needsInput(): Boolean = this.position == this.limit

    fun needsDictionary(): Boolean = this.mode == DICTIONARY

    fun finished(): Boolean = this.mode == DONE

    // The JDK drops the input with the native stream, so needsInput() is true afterwards.
    fun end() {
        this.closed = true
        this.input = ByteArray(0)
        this.position = 0
        this.limit = 0
    }

    fun inflate(buffer: ByteArray): Int = this.inflate(buffer, 0, buffer.size)

    fun inflate(buffer: ByteArray, offset: Int, count: Int): Int {
        if (offset < 0 || count < 0 || offset > buffer.size - count)
            throw IndexOutOfBoundsException("Range [$offset, $offset + $count) out of bounds for length ${buffer.size}")
        if (this.closed)
            throw IllegalStateException("Inflater has been closed")

        var written = 0
        while (true) {
            when (this.mode) {
                HEADER -> {
                    if (!this.need(16))
                        return written
                    if ((((this.hold and 0xff) shl 8) + (this.hold ushr 8)) % 31 != 0)
                        return this.fail("incorrect header check")
                    if (this.hold and 0x0f != 8)
                        return this.fail("unknown compression method")
                    if (((this.hold ushr 4) and 0x0f) + 8 > 15)
                        return this.fail("invalid window size")
                    this.mode = if (this.hold and 0x2000 != 0) DICTIONARY_ID else TYPE
                    this.drop(16)
                }
                DICTIONARY_ID -> {
                    if (!this.field(4))
                        return written
                    this.mode = DICTIONARY
                }
                DICTIONARY -> return written
                TYPE -> {
                    if (this.last) {
                        this.drop(this.bits and 7)
                        this.fieldBytes = 0
                        this.field = 0L
                        this.mode = if (this.nowrap) DONE else CHECK
                    } else {
                        if (!this.need(3))
                            return written
                        this.last = this.hold and 1 != 0
                        val type = (this.hold ushr 1) and 3
                        this.drop(3)
                        when (type) {
                            0 -> {
                                this.drop(this.bits and 7)
                                this.fieldBytes = 0
                                this.field = 0L
                                this.mode = STORED
                            }
                            1 -> {
                                this.fixed()
                                this.mode = LENGTH
                            }
                            2 -> this.mode = TABLE
                            else -> return this.fail("invalid block type")
                        }
                    }
                }
                STORED -> {
                    if (!this.field(4))
                        return written
                    // LEN and its complement NLEN, each little-endian.
                    val stored = (((this.field ushr 24) and 0xffL) or (((this.field ushr 16) and 0xffL) shl 8)).toInt()
                    val complement = ((this.field and 0xffL) shl 8 or ((this.field ushr 8) and 0xffL)).toInt()
                    if (stored != (complement xor 0xffff))
                        return this.fail("invalid stored block lengths")
                    this.length = stored
                    this.mode = COPY
                }
                COPY -> {
                    if (this.length == 0) {
                        this.mode = TYPE
                    } else {
                        if (this.position == this.limit || written == count)
                            return written
                        this.put(this.input[this.position], buffer, offset + written)
                        this.position++
                        written++
                        this.length--
                    }
                }
                TABLE -> {
                    if (!this.need(14))
                        return written
                    this.literals = (this.hold and 0x1f) + 257
                    this.distances = ((this.hold ushr 5) and 0x1f) + 1
                    this.codes = ((this.hold ushr 10) and 0x0f) + 4
                    this.drop(14)
                    if (this.literals > 286 || this.distances > 30)
                        return this.fail("too many length or distance symbols")
                    this.have = 0
                    this.mode = CODE_LENGTHS
                }
                CODE_LENGTHS -> {
                    while (this.have < this.codes) {
                        if (!this.need(3))
                            return written
                        this.lengths[ORDER[this.have]] = this.hold and 7
                        this.drop(3)
                        this.have++
                    }
                    while (this.have < 19) {
                        this.lengths[ORDER[this.have]] = 0
                        this.have++
                    }
                    // The code of the code lengths must be complete; one without any code reads every length as 0.
                    val left = this.build(this.lengths, 0, 19, this.lengthCount, this.lengthSymbol)
                    this.lengthMax = this.builtMax
                    if (left < 0 || left > 0 && this.lengthMax > 0)
                        return this.fail("invalid code lengths set")
                    this.have = 0
                    this.repeat = -1
                    this.mode = LENGTH_LENGTHS
                }
                LENGTH_LENGTHS -> {
                    while (this.have < this.literals + this.distances) {
                        if (this.repeat < 0) {
                            val symbol = if (this.lengthMax == 0) this.zero() else this.decode(this.lengthCount, this.lengthSymbol, this.lengthMax)
                            if (symbol == NEED)
                                return written
                            if (symbol < 16) {
                                this.lengths[this.have] = symbol
                                this.have++
                                continue
                            }
                            this.repeat = symbol
                        }
                        val width = if (this.repeat == 16) 2 else if (this.repeat == 17) 3 else 7
                        if (!this.need(width))
                            return written
                        var times = this.hold and ((1 shl width) - 1)
                        this.drop(width)
                        var value = 0
                        if (this.repeat == 16) {
                            if (this.have == 0)
                                return this.fail("invalid bit length repeat")
                            value = this.lengths[this.have - 1]
                            times += 3
                        } else if (this.repeat == 17) {
                            times += 3
                        } else {
                            times += 11
                        }
                        this.repeat = -1
                        if (this.have + times > this.literals + this.distances)
                            return this.fail("invalid bit length repeat")
                        while (times > 0) {
                            this.lengths[this.have] = value
                            this.have++
                            times--
                        }
                    }
                    if (this.lengths[256] == 0)
                        return this.fail("invalid code -- missing end-of-block")
                    val literalLeft = this.build(this.lengths, 0, this.literals, this.lengthCount, this.lengthSymbol)
                    this.lengthMax = this.builtMax
                    if (literalLeft < 0 || literalLeft > 0 && this.lengthMax != 1)
                        return this.fail("invalid literal/lengths set")
                    val distanceLeft = this.build(this.lengths, this.literals, this.distances, this.distanceCount, this.distanceSymbol)
                    this.distanceMax = this.builtMax
                    if (distanceLeft < 0 || distanceLeft > 0 && this.distanceMax != 1)
                        return this.fail("invalid distances set")
                    this.mode = LENGTH
                }
                LENGTH -> {
                    val symbol = this.decode(this.lengthCount, this.lengthSymbol, this.lengthMax)
                    if (symbol == NEED)
                        return written
                    if (symbol == INVALID || symbol > 285)
                        return this.fail("invalid literal/length code")
                    if (symbol < 256) {
                        this.length = symbol
                        this.mode = LITERAL
                    } else if (symbol == 256) {
                        this.mode = TYPE
                    } else {
                        this.length = LENGTH_BASE[symbol - 257]
                        this.extra = LENGTH_EXTRA[symbol - 257]
                        this.mode = LENGTH_EXTRA_BITS
                    }
                }
                LITERAL -> {
                    if (written == count)
                        return written
                    this.put(this.length.toByte(), buffer, offset + written)
                    written++
                    this.mode = LENGTH
                }
                LENGTH_EXTRA_BITS -> {
                    if (!this.need(this.extra))
                        return written
                    this.length += this.hold and ((1 shl this.extra) - 1)
                    this.drop(this.extra)
                    this.mode = DISTANCE
                }
                DISTANCE -> {
                    val symbol = this.decode(this.distanceCount, this.distanceSymbol, this.distanceMax)
                    if (symbol == NEED)
                        return written
                    if (symbol == INVALID || symbol > 29)
                        return this.fail("invalid distance code")
                    this.distance = DISTANCE_BASE[symbol]
                    this.extra = DISTANCE_EXTRA[symbol]
                    this.mode = DISTANCE_EXTRA_BITS
                }
                DISTANCE_EXTRA_BITS -> {
                    if (!this.need(this.extra))
                        return written
                    this.distance += this.hold and ((1 shl this.extra) - 1)
                    this.drop(this.extra)
                    this.mode = MATCH
                }
                MATCH -> {
                    if (written == count)
                        return written
                    if (this.distance > this.total)
                        return this.fail("invalid distance too far back")
                    while (this.length > 0 && written < count) {
                        this.put(this.window[((this.total - this.distance) and 0x7fffL).toInt()], buffer, offset + written)
                        written++
                        this.length--
                    }
                    if (this.length == 0)
                        this.mode = LENGTH
                }
                CHECK -> {
                    if (!this.field(4))
                        return written
                    if (this.field != ((this.adlerB.toLong() shl 16) or this.adlerA.toLong()))
                        return this.fail("incorrect data check")
                    this.mode = DONE
                }
                DONE -> return written
                else -> throw DataFormatException(this.message)
            }
        }
    }

    /** Ends the stream with zlib's message: this call and every later one throw it. */
    private fun fail(why: String): Int {
        this.message = why
        this.mode = BAD
        throw DataFormatException(why)
    }

    /** Whether at least [count] bits are held, the bytes they need taken from the input one at a time. */
    private fun need(count: Int): Boolean {
        while (this.bits < count) {
            if (this.position == this.limit)
                return false
            this.hold = this.hold or ((this.input[this.position].toInt() and 0xff) shl this.bits)
            this.position++
            this.bits += 8
        }
        return true
    }

    private fun drop(count: Int) {
        this.hold = this.hold ushr count
        this.bits -= count
    }

    /** Whether the [count] bytes of a big-endian field are read into [field], resuming where the last call stopped. */
    private fun field(count: Int): Boolean {
        while (this.fieldBytes < count) {
            if (this.position == this.limit)
                return false
            this.field = (this.field shl 8) or (this.input[this.position].toLong() and 0xffL)
            this.position++
            this.fieldBytes++
        }
        this.fieldBytes = 0
        return true
    }

    /** A byte of the output: into the caller's buffer, the window of the last 32 KiB and the adler32 sums. */
    private fun put(value: Byte, buffer: ByteArray, at: Int) {
        buffer[at] = value
        this.window[(this.total and 0x7fffL).toInt()] = value
        this.total++
        this.adlerA = (this.adlerA + (value.toInt() and 0xff)) % 65521
        this.adlerB = (this.adlerB + this.adlerA) % 65521
    }

    /** A length of the code of the code lengths that has no codes at all, as zlib reads it: one bit, the length 0. */
    private fun zero(): Int {
        if (!this.need(1))
            return NEED
        this.drop(1)
        return 0
    }

    /**
     * The symbol of the next code of a canonical Huffman code, puff's decode: the bits are taken one at a time
     * from the low end, the input read as they are needed. [NEED] when the input ends first; [INVALID] for a
     * code the set does not have.
     */
    private fun decode(count: IntArray, symbol: IntArray, max: Int): Int {
        var code = 0
        var first = 0
        var index = 0
        var length = 1
        val longest = if (max < 1) 1 else max
        while (length <= longest) {
            if (!this.need(length))
                return NEED
            code = code or ((this.hold ushr (length - 1)) and 1)
            val counted = count[length]
            if (code - counted < first) {
                this.drop(length)
                return symbol[index + code - first]
            }
            index += counted
            first += counted
            first = first shl 1
            code = code shl 1
            length++
        }
        this.drop(longest)
        return INVALID
    }

    /** The longest code [build] counted. */
    private var builtMax = 0

    /**
     * puff's construct: the count of codes of each length and the symbols in canonical order, of the [n]
     * lengths at [from]. Negative for an over-subscribed set, positive for an incomplete one, 0 for a complete one.
     */
    private fun build(source: IntArray, from: Int, n: Int, count: IntArray, symbol: IntArray): Int {
        var length = 0
        while (length <= 15) {
            count[length] = 0
            length++
        }
        var index = 0
        while (index < n) {
            val bitLength = source[from + index]
            count[bitLength] = count[bitLength] + 1
            index++
        }
        this.builtMax = 0
        length = 15
        while (length >= 1 && this.builtMax == 0) {
            if (count[length] != 0)
                this.builtMax = length
            length--
        }
        if (count[0] == n)
            return 0

        var left = 1
        length = 1
        while (length <= 15) {
            left = left shl 1
            left -= count[length]
            if (left < 0)
                return left
            length++
        }

        val offsets = IntArray(16)
        length = 1
        while (length < 15) {
            offsets[length + 1] = offsets[length] + count[length]
            length++
        }
        index = 0
        while (index < n) {
            val bitLength = source[from + index]
            if (bitLength != 0) {
                symbol[offsets[bitLength]] = index
                offsets[bitLength] = offsets[bitLength] + 1
            }
            index++
        }
        return left
    }

    /** The fixed code of a block of type 1: literals 0-143 in 8 bits, 144-255 in 9, 256-279 in 7, 280-287 in 8; 30 distances in 5. */
    private fun fixed() {
        var symbol = 0
        while (symbol < 288) {
            this.lengths[symbol] = if (symbol < 144) 8 else if (symbol < 256) 9 else if (symbol < 280) 7 else 8
            symbol++
        }
        this.build(this.lengths, 0, 288, this.lengthCount, this.lengthSymbol)
        this.lengthMax = this.builtMax
        symbol = 0
        while (symbol < 30) {
            this.lengths[symbol] = 5
            symbol++
        }
        this.build(this.lengths, 0, 30, this.distanceCount, this.distanceSymbol)
        this.distanceMax = this.builtMax
    }

    private companion object {
        const val HEADER = 0
        const val DICTIONARY_ID = 1
        const val DICTIONARY = 2
        const val TYPE = 3
        const val STORED = 4
        const val COPY = 5
        const val TABLE = 6
        const val CODE_LENGTHS = 7
        const val LENGTH_LENGTHS = 8
        const val LENGTH = 9
        const val LITERAL = 10
        const val LENGTH_EXTRA_BITS = 11
        const val DISTANCE = 12
        const val DISTANCE_EXTRA_BITS = 13
        const val MATCH = 14
        const val CHECK = 15
        const val DONE = 16
        const val BAD = 17

        const val NEED = -1
        const val INVALID = -2

        // RFC 1951 3.2.5 and 3.2.7, as puff.c has them.
        val ORDER = intArrayOf(16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15)
        val LENGTH_BASE = intArrayOf(3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258)
        val LENGTH_EXTRA = intArrayOf(0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0)
        val DISTANCE_BASE = intArrayOf(1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577)
        val DISTANCE_EXTRA = intArrayOf(0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13)
    }
}
