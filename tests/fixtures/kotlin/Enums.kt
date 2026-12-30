// Enum classes (#2347): entries, name, ordinal, entries and values(), valueOf, constructor properties
// given by position, by name and by default, member functions reading this, its properties and other
// entries, a companion, equality and order by ordinal, and when over every entry without an else.
// Written for this repository.
package enums

enum class State { IDLE, BUFFERING, READY, ENDED }

enum class Speed(val percent: Int, val label: String = "x", private val fast: Boolean = false) {
    SLOW(50, "slow"),
    NORMAL(100),
    FAST(fast = true, percent = 200, label = "fast"),
    ;

    fun scaled(value: Int): Int = value * percent / 100

    fun isFast(): Boolean = fast || this == FAST

    fun next(): Speed = when (this) {
        SLOW -> NORMAL
        NORMAL -> FAST
        FAST -> FAST
    }

    companion object {
        const val COUNT = 3

        fun of(percent: Int): Speed = if (percent < 100) SLOW else if (percent == 100) NORMAL else FAST
    }
}

private fun state(index: Int): State = State.entries[index and 3]

fun ordinal(index: Int): Int = state(index).ordinal

fun name(index: Int): String = state(index).name

fun text(index: Int): String = "state ${state(index)} of ${State.values().size}"

fun parse(index: Int): Int {
    val name = when (index and 3) {
        0 -> "IDLE"
        1 -> "READY"
        2 -> "ENDED"
        else -> "LOST"
    }
    return State.valueOf(name).ordinal
}

fun describe(index: Int): Int = when (state(index)) {
    State.IDLE -> 10
    State.BUFFERING, State.READY -> 20
    State.ENDED -> 30
}

fun branch(index: Int): Int {
    var result = 0
    when (state(index)) {
        State.READY -> result = 1
        State.ENDED -> result = 2
        else -> result = 3
    }
    return result
}

fun compare(a: Int, b: Int): Int {
    val x = state(a)
    val y = state(b)
    var result = 0
    if (x == y) result += 1
    if (x != y) result += 2
    if (x < y) result += 4
    if (x >= y) result += 8
    if (x === State.READY) result += 16
    return result
}

fun speeds(value: Int): Int {
    var sum = 0
    for (speed in Speed.entries) {
        sum += speed.scaled(value and 0xFFFF) + speed.ordinal
        if (speed.isFast()) sum += 1000
    }
    return sum + Speed.COUNT + Speed.of(value).percent + Speed.of(value).next().ordinal * 7
}

fun labels(index: Int): String {
    val speed = Speed.entries[index and 1]
    return speed.label + "/" + speed.next().label + "/" + Speed.valueOf("FAST").label
}
