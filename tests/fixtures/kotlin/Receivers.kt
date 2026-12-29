// Function types with receivers and extensions of qualified types (#2685): a lambda with a receiver
// passed, with the default {}, called on the receiver and as a function of it, with a parameter of
// its own, stored, of a nested receiver type; extensions of a nested class; a local of the function
// around the lambda and a member of the receiver of its name. The shapes of Passes, Upscaling and
// Conversion. Written for this repository.
package receivers

class Uniforms {
    var sum = 0

    fun set(name: String, v: Int) {
        sum = sum * 3 + name.length + v
    }
}

object Passes {
    class Planes(var luma: Int, var chroma: Int)
}

private fun draw(seed: Int, uniforms: Uniforms.() -> Unit = {}): Int {
    val u = Uniforms()
    u.set("seed", seed % 1000)
    u.uniforms()
    return u.sum
}

private fun twice(uniforms: Uniforms.() -> Unit): Int {
    val u = Uniforms()
    uniforms(u)
    uniforms.invoke(u)
    return u.sum
}

fun passed(a: Int): Int = draw(a) { set("uSize", a % 100) } + draw(a) + twice { set("x", 1) }

fun parameters(a: Int): Int {
    val scaled: Uniforms.(Int) -> Int = { k -> set("k", k); sum * 2 }
    val each: Uniforms.(Int) -> Int = { set("i", it); sum }
    return Uniforms().scaled(a % 100) + Uniforms().each(3)
}

fun Passes.Planes.total(): Int = luma + chroma

val Passes.Planes.half: Int get() = luma / 2

fun nested(a: Int): Int {
    val planes = Passes.Planes(a % 1000, 3)
    val bump: Passes.Planes.() -> Unit = { luma += 1; chroma = total() }
    planes.bump()
    return planes.total() * 10 + planes.half
}

fun shadowed(a: Int): Int {
    val sum = 5
    val read: Uniforms.() -> Int = { set("s", a % 10); sum }
    return Uniforms().read()
}

fun members(a: Int): Int {
    val set = 40
    val write: Uniforms.() -> Int = { set("m", a % 10); sum + set }
    return Uniforms().write()
}
