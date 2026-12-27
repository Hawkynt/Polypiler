// Exception classes of the module deriving from Kotlin's (#2699): thrown, caught by their own class, by
// a base of the module and by the library class they derive from, in every order; a property of its own
// beside the message; a type test and a cast of the caught exception. MediaItem's NfoFormatException.
// Written for this repository.
package exceptionclasses

class NfoFormatException(message: String) : IllegalArgumentException(message)
open class AppError(val code: Int) : RuntimeException("app $code")
class DeepError(code: Int) : AppError(code)
class Silent : IllegalStateException()

private fun parse(i: Int): String {
    if (i < 0) throw NfoFormatException("negative $i")
    if (i == 0) throw DeepError(7)
    if (i == 1) throw AppError(3)
    if (i == 2) throw Silent()
    if (i == 3) throw IllegalArgumentException("plain")
    return "ok $i"
}

fun tryIt(i: Int): String = try {
    parse(i)
} catch (e: NfoFormatException) {
    "nfo " + e.message
} catch (e: DeepError) {
    "deep " + e.code + " " + e.message
} catch (e: AppError) {
    "app " + e.code
} catch (e: IllegalArgumentException) {
    "iae " + e.message
} catch (e: IllegalStateException) {
    "ise " + (e is Silent)
}

fun broad(i: Int): String = try {
    parse(i)
} catch (e: IllegalArgumentException) {
    "iae " + (e is NfoFormatException)
} catch (e: RuntimeException) {
    "rt " + (e as? AppError)?.code
}

fun nested(i: Int): String {
    var log = ""
    try {
        try {
            parse(i)
        } catch (e: AppError) {
            log += "inner app;"
            throw NfoFormatException("again ${e.code}")
        } finally {
            log += "finally;"
        }
    } catch (e: IllegalArgumentException) {
        log += "outer " + e.message
    } catch (e: Exception) {
        log += "other"
    }
    return log
}
