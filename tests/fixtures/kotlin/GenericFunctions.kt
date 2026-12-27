// Generic functions of the file (#2545): type arguments inferred from scalars, optionals, lists and
// each other, given explicitly, two type parameters, a lambda typed by the others, recursion, an
// inferred result, a bound, and one function specialized for several types, a class among them.
// Written for this repository.
package genericfunctions

private fun <T> id(x: T): T = x

private fun <T> resolve(own: T?, folder: T?, household: T): T = own ?: folder ?: household

private fun <T> head(xs: List<T>, fallback: T): T = if (xs.isEmpty()) fallback else xs[0]

private fun <A, B> second(a: A, b: B): B = b

private fun <T> twice(x: T, step: (T) -> T): T = step(step(x))

private fun <T> settle(x: T, rounds: Int): T = if (rounds <= 0) x else settle(x, rounds - 1)

private fun <T : Comparable<T>> larger(a: T, b: T) = if (a > b) a else b

fun identity(a: Int): Long = id(a) + id(a.toLong() * 2) + id<Long>(3L)

fun layered(a: Int): Int {
    val own: Int? = if (a > 5) a else null
    val folder: Int? = if (a % 2 == 0) 2 else null
    return resolve(own, folder, -1)
}

fun first(a: Int): Int = head(listOf(a, a + 1), 0) + head(listOf<Int>(), 7) + second("x", a)

fun doubled(a: Int): Long = twice(a.toLong()) { it * 2 } + twice(a) { it + 1 }

fun settled(a: Int): Int = settle(a, a and 15)

fun largest(a: Int): Double = larger(a, 3).toDouble() + larger(a * 0.5, 1.25)

class Box(val n: Int)

fun boxed(a: Int): Int = id(Box(a)).n + second(a, Box(2)).n + head(listOf(Box(a + 1)), Box(0)).n
