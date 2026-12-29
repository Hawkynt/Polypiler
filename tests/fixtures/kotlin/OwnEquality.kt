// A class's own equals, hashCode and toString (#2834): the shapes MediaDroyd's LocalFile, Cached and
// DocumentEntry take - an object equal to another of its class with the same key, a hash of the key, a
// text of its own - compared with == and !=, searched for in a list, against null and against an object
// of another class of its hierarchy. Written for this repository.
package ownequality

class Path(val text: String, val size: Int) {
    override fun equals(other: Any?): Boolean = other is Path && other.text == text

    override fun hashCode(): Int = text.hashCode()

    override fun toString(): String = "Path(" + text + ")"
}

open class Shape(val sides: Int) {
    override fun equals(other: Any?): Boolean {
        if (this === other) return true
        if (other !is Shape) return false
        return other.sides == sides
    }

    override fun hashCode(): Int = sides * 31
}

class Square(val edge: Int) : Shape(4) {
    override fun toString(): String = "Square " + edge
}

class Bytes(val data: ByteArray) {
    override fun equals(other: Any?): Boolean = other is Bytes && other.data.contentEquals(data)

    override fun hashCode(): Int = data.size
}

class Plain(val n: Int)

fun paths(n: Int): String {
    val a = Path("a" + (n % 3), n)
    val b = Path("a" + (n % 2), n + 1)
    val c: Path? = if (n > 0) Path("a" + (n % 3), 0) else null
    return "" + (a == b) + " " + (a != b) + " " + (a == c) + " " + (c == null) + " " + (a.hashCode() == b.hashCode()) + " " + a + " " + "$b"
}

fun shapes(n: Int): String {
    val square = Square(n)
    val shape = Shape(n and 7)
    val other: Shape = Square(n + 1)
    return "" + (square == shape) + " " + (shape == square) + " " + (square == other) + " " + (square === other) + " " + square + " " + shape.hashCode() + " " + square.equals(null)
}

fun search(n: Int): String {
    val list = listOf(Path("x", 1), Path("y", 2), Path("x", 3))
    val found = list.indexOf(Path(if (n % 2 == 0) "x" else "y", n))
    return "" + found + " " + list.contains(Path("z", n)) + " " + list.indexOf(Path("x", 0)) + " " + Path("" + n, 0).hashCode() + " " + "".hashCode() + " " + (listOf(Path("a", n)) == listOf(Path("a", 0)))
}

fun bytes(n: Int): String {
    val a = Bytes(ByteArray(n and 3) { it.toByte() })
    val b = Bytes(ByteArray(n and 1) { it.toByte() })
    return "" + (a == b) + " " + (a.hashCode() == b.hashCode()) + " " + (Plain(n) == Plain(n))
}
