// Interfaces and inheritance (#2367): interfaces with abstract and default members and properties,
// an interface extending another, classes implementing them with override, abstract and open classes
// with abstract, open and overriding functions, super calls, constructors that call the base class's,
// a sealed interface with an exhaustive when, is, !is, as and as? with smart casts, and the
// ClassCastException of a wrong cast. Written for this repository.
package inheritance

interface Shape {
    val name: String

    fun area(): Int

    fun describe(): String = "$name of ${area()}"
}

interface Scaled : Shape {
    fun scale(factor: Int): Int = area() * factor
}

class Square(val side: Int) : Scaled {
    override val name: String get() = "square"

    override fun area(): Int = side * side
}

class Rect(override val name: String, val w: Int, val h: Int) : Shape {
    override fun area(): Int = w * h

    override fun describe(): String = "rect " + super.describe()
}

abstract class Animal(val legs: Int) {
    abstract fun sound(): String

    open fun walk(): String = "walks on $legs"

    fun intro(): String = sound() + ", " + walk()
}

open class Dog(legs: Int) : Animal(legs) {
    override fun sound(): String = "woof"
}

class Puppy(val age: Int) : Dog(4) {
    override fun sound(): String = "yip"

    override fun walk(): String = "tumbles at $age, " + super.walk()
}

sealed interface Signal

class Tone(val hz: Int) : Signal

class Silence(val ms: Int) : Signal

class Chord(val low: Int, val high: Int) : Signal

private fun measure(signal: Signal): Int = when (signal) {
    is Tone -> signal.hz
    is Silence -> -signal.ms
    is Chord -> signal.high - signal.low
}

private fun pick(index: Int): Shape = if (index % 2 == 0) Square(index) else Rect("box", index, 3)

fun shapes(index: Int): String {
    val square = Square(index)
    val rect = Rect("plate", index, 2)
    val all: List<Shape> = listOf(square, rect, pick(index))
    return all.joinToString(" | ") { it.describe() } + " ; " + square.scale(3) + " " + rect.name
}

fun animals(index: Int): String {
    val pet: Animal = if (index > 0) Puppy(index) else Dog(index)
    val dog: Dog = Dog(index + 2)
    return pet.intro() + " / " + dog.intro() + " / " + pet.legs
}

fun signals(index: Int): Int = measure(Tone(index)) + measure(Silence(index * 2)) + measure(Chord(index, index * 3))

fun tests(index: Int): String {
    val shape = pick(index)
    val square = shape as? Square
    val isRect = shape is Rect
    val notSquare = shape !is Square
    val side = if (shape is Square && shape.side > 2) shape.side else -1
    return "${square?.side} $isRect $notSquare $side ${shape.area()}"
}

fun smartCasts(index: Int): Int {
    val shape = pick(index)
    if (shape !is Rect) return -1
    return shape.w + shape.h
}

fun wrongCast(index: Int): Int {
    val shape: Shape = Rect("r", index, 1)
    return (shape as Square).side
}
