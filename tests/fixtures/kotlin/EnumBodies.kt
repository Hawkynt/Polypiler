// Properties of the body of an enum class (#2544): getters with an expression and with a block, an
// initializer over the entry's constructor properties, an inferred type, and reads of them on an
// entry, on a value, in a when and inside a member function; entries whose arguments are computed
// from constants.
// Written for this repository.
package enumbodies

enum class Mode(val label: String, val weight: Int) {
    OFF("Off", 0),
    LOW("Low", 1),
    MOTION("Motion", 3),
    ;

    val moving: Boolean get() = this == MOTION

    val size = label.length

    val heavy: Boolean
        get() {
            return weight > 1
        }

    val code get() = label + weight

    fun cost(frames: Int): Int = if (heavy) frames * weight + size else frames + size
}

enum class Shape(val label: String, val ratio: Float?, val hint: String) {
    AUTO("Auto", null, "As its pixels"),
    FOUR_THREE("4:3", 4f / 3f, "The old " +
        "television"),
    WIDE("16:9", 16f / 9f, "Wide"),
    ;

    val width: Int get() = ((ratio ?: 1f) * 900f).toInt()
}

fun shape(index: Int): String {
    val s = Shape.entries[(index and 3) % 3]
    return "${s.label} ${s.width} ${s.hint} ${s.ratio == null}"
}

private fun mode(index: Int): Mode = Mode.entries[(index and 3) % 3]

fun moving(index: Int): Boolean = mode(index).moving

fun size(index: Int): Int = mode(index).size + Mode.LOW.size

fun code(index: Int): String = "mode ${mode(index).code}"

fun cost(index: Int, frames: Int): Int = mode(index).cost(frames)

fun rank(index: Int): Int {
    val m = mode(index)
    return when {
        m.moving -> 1
        m.heavy -> 2
        else -> 3
    }
}
