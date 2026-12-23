// Callable references (#2366): ::f of a function of the file, Owner::f of an object, C::f unbound
// with the receiver first, c::f bound with the receiver evaluated where the reference stands, ::C of
// a constructor, ::p and c::p of properties, an overload chosen by the function type expected, a
// reference passed to the inline functions of the standard library and to functions of the file,
// and C::class.simpleName. Written for this repository.
package references

class Gauge(var level: Int) {
    fun read(): Int = level

    fun scaled(factor: Int): Int = level * factor
}

data class Span(val from: Int, val to: Int) {
    val width: Int get() = to - from
}

object Tables {
    fun double(value: Int): Int = value * 2
}

private val bias = 11

private fun square(value: Int): Int = value * value

private fun isOdd(value: Int): Boolean = value % 2 != 0

private fun join(left: Int, right: Int): Int = left * 10 + right

private fun pick(value: Int): Int = value + 1

private fun pick(value: Int, other: Int): Int = value - other

private fun apply(value: Int, transform: (Int) -> Int): Int = transform(value)

private fun combine(left: Int, right: Int, by: (Int, Int) -> Int): Int = by(left, right)

fun functions(index: Int): Int {
    val f = ::square
    val g: (Int) -> Int = Tables::double
    return f(index) + g(index) + apply(index, ::square) + combine(index, 3, ::join)
}

fun overloads(index: Int): Int {
    val one: (Int) -> Int = ::pick
    val two: (Int, Int) -> Int = ::pick
    return one(index) * 100 + two(index, 4)
}

fun bound(index: Int): Int {
    var gauge = Gauge(index)
    val read = gauge::read
    val scale = gauge::scaled
    gauge = Gauge(index + 50)
    return read() * 1000 + scale(3) + gauge.read()
}

fun boundChanged(index: Int): Int {
    val gauge = Gauge(index)
    val read = gauge::read
    gauge.level = index * 3
    return read()
}

fun unbound(index: Int): Int {
    val read: (Gauge) -> Int = Gauge::read
    val scaled = Gauge::scaled
    val width = Span::width
    return read(Gauge(index)) + scaled(Gauge(2), index) + width(Span(index, 20))
}

fun constructors(index: Int): Int {
    val make = ::Gauge
    val span: (Int, Int) -> Span = ::Span
    return make(index).read() + span(index, index * 4).width
}

fun properties(index: Int): Int {
    val level = Gauge(index)::level
    val read = ::bias
    return level() + read()
}

fun library(index: Int): String {
    val values = listOf(index, index + 1, index + 2, index + 3)
    val squares = values.map(::square)
    val odd = values.filter(::isOdd)
    val any = values.any(::isOdd)
    val total = values.fold(0, ::join)
    val doubled = index.let(Tables::double)
    val gauges = values.map(::Gauge)
    val levels = gauges.map(Gauge::read)
    return "$squares $odd $any $total $doubled $levels ${values.sumOf(::square)}"
}

fun names(index: Int): String {
    val gauge = Gauge(index)
    return "${Gauge::class.simpleName} ${gauge::class.simpleName} ${Span::class.simpleName} ${Tables::class.simpleName}"
}
