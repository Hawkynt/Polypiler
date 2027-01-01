// Exception handling (#2368): try as a statement and as a value, catch clauses chosen by Kotlin's
// classes (an IllegalArgumentException that is a NumberFormatException, the bounds of a string that
// are an IndexOutOfBoundsException), finally on every way out, a throw out of a catch clause, the
// message of an exception, and runCatching with getOrNull, getOrDefault, getOrElse and isSuccess.
// Written for this repository.
package exceptions

class Counter {
    var count = 0
}

private fun parse(text: String, index: Int): Int {
    if (index < 0) throw NumberFormatException("negative $text")
    return index * 2
}

private fun guarded(counter: Counter, index: Int): Int {
    try {
        return 100 / index
    } finally {
        counter.count += 1
    }
}

private fun weigh(left: Int, right: Int): Int = left * 1000 + right

fun divide(index: Int): Int = try {
    1000 / index
} catch (e: ArithmeticException) {
    -1
}

fun classify(index: Int): String {
    val word = "kotlin"
    val result = try {
        when {
            index % 5 == 0 -> word.substring(index).length
            index % 3 == 0 -> parse(word, -index)
            index % 2 == 0 -> error("even $index")
            index < 0 -> throw UnsupportedOperationException("below")
            else -> 10 / (index - 1)
        }
    } catch (e: IllegalArgumentException) {
        -(e.message ?: "").length
    } catch (e: IndexOutOfBoundsException) {
        -1000
    } catch (e: IllegalStateException) {
        -(e.message?.length ?: 0) * 10
    } catch (e: Exception) {
        -2000
    }
    return "$index -> $result"
}

fun cleanUp(index: Int): String {
    val counter = Counter()
    var log = ""
    for (step in 0 until 4) {
        try {
            if (step == index) break
            log += "s$step"
        } finally {
            counter.count += 10
        }
    }
    val total = try {
        guarded(counter, index)
    } catch (e: ArithmeticException) {
        counter.count * -1
    } finally {
        log += "!"
    }
    return "$log $total ${counter.count}"
}

fun rethrown(index: Int): Int {
    var trace = 0
    val value = try {
        try {
            if (index > 3) throw IllegalStateException("big") else 7 / (index - 2)
        } catch (e: ArithmeticException) {
            trace += 1
            throw IllegalArgumentException("wrapped")
        } finally {
            trace += 10
        }
    } catch (e: IllegalArgumentException) {
        trace += 100
        -3
    } catch (e: IllegalStateException) {
        trace += 1000
        -4
    }
    return weigh(value, trace)
}

fun inArguments(index: Int): Int = weigh(
    try { 50 / index } catch (e: ArithmeticException) { 9 },
    listOf(index, index - 1, 0).sumOf { divisor -> try { 12 / divisor } catch (e: ArithmeticException) { 1 } },
)

fun caught(index: Int): String {
    val half = runCatching { 100 / (index % 4) }.getOrNull()
    val fallback = runCatching { 100 / (index % 3) }.getOrDefault(-1)
    val reason = runCatching { if (index < 0) error("minus") else "i$index" }.getOrElse { it.message ?: "?" }
    val counted = runCatching { check(index != 7) { "seven" }; index }.getOrElse { e -> (e.message ?: "").length }
    val ok = runCatching { 10 / index }.isSuccess
    var effect = 1
    runCatching { effect = 64 / index }
    return "$half $fallback $reason $counted $ok $effect"
}
