// Objects with supertypes (#2580): data objects of sealed interfaces beside data classes, an object
// that implements an interface (the do-nothing implementation), one that extends an abstract class,
// passed as their supertype, tested with is, compared with == and named in a when without an else.
// The shapes of MediaDroyd's PlaybackMath.Previous, NeuralSelfTest.Outcome and ScreenKeeper.Nothing.
// Each public function answers the same whether the state of the file is fresh or left by earlier
// calls. Written for this repository.
package singletons

sealed interface Previous {
    data object Restart : Previous
    data class GoTo(val index: Int) : Previous
}

sealed interface Outcome {
    data object Ended : Outcome
    data object Skipped : Outcome
    data class Frames(val count: Int) : Outcome
}

interface Keeper {
    fun keepOn(on: Boolean): Int
}

private object Nothing : Keeper {
    var last = 0

    override fun keepOn(on: Boolean): Int {
        last = if (on) 1 else 2
        return 0
    }
}

private class Counting(private val step: Int) : Keeper {
    override fun keepOn(on: Boolean): Int = if (on) step else -step
}

abstract class Shape(val sides: Int) {
    abstract fun area(): Int

    fun describe(): Int = sides * 100 + area()
}

object UnitSquare : Shape(4) {
    const val SIZE = 1

    override fun area(): Int = SIZE * SIZE
}

class Rectangle(private val w: Int, private val h: Int) : Shape(4) {
    override fun area(): Int = w * h
}

private const val RESTART_THRESHOLD_MS = 3000L

fun previous(positionMs: Long, index: Int): Previous =
    if (positionMs > RESTART_THRESHOLD_MS || index == 0) Previous.Restart else Previous.GoTo(index - 1)

fun previousCode(a: Int): Int {
    val p = previous((a and 0xff).toLong() * 100, (a and 0xff) % 5)
    val code = when (p) {
        Previous.Restart -> -1
        is Previous.GoTo -> p.index
    }
    val restart = if (p == Previous.Restart) 10 else 0
    val tested = if (p is Previous.Restart) 100 else 0
    return code + restart + tested
}

fun outcome(a: Int): Int {
    val o: Outcome = when (a and 3) {
        0 -> Outcome.Ended
        1 -> Outcome.Skipped
        else -> Outcome.Frames(a and 0xff)
    }
    return when (o) {
        Outcome.Ended -> -1
        Outcome.Skipped -> -2
        is Outcome.Frames -> o.count
    }
}

private fun keeper(a: Int): Keeper = if (a > 0) Counting(a and 0xff) else Nothing

fun keep(a: Int): Int {
    val k = keeper(a)
    val on = k.keepOn(true) * 10 + k.keepOn(false)
    Nothing.keepOn(a % 2 == 0)
    return on * 10 + Nothing.last
}

fun shapes(a: Int): Int {
    val s: Shape = if (a and 1 == 0) UnitSquare else Rectangle(a and 7, 3)
    val same = if (s === UnitSquare) 1 else 0
    return s.describe() * 10 + same + UnitSquare.area() + UnitSquare.SIZE
}
