// java.io.File as a path (#2720): the shapes MediaDroyd's FsFile and AppFolder take of a path -
// normalized, split into its name and its parent, its extension, a child resolved against a parent of
// a String, a File or none - with equality and the hash Java gives it. No call touches the file
// system, so the recording holds on any machine. Written for this repository.
package javafiles

import java.io.File

fun shape(n: Int): String {
    val paths = arrayOf("", "/", "a", "a//b/", "/x/y.tar.gz", ".hidden", "dir/", "../up/z.txt")
    val suffix = if ((n and 1) == 1) "/" else ""
    var text = ""
    for (path in paths) {
        val f = File(path + suffix)
        text += "<" + f.path + "|" + f.name + "|" + f.parent + "|" + f.isAbsolute + "|" + f.extension + "|" +
            f.nameWithoutExtension + "|" + f.hashCode() + ">"
    }
    return text
}

fun child(n: Int): String {
    val parents = arrayOf("", "/", "base", "base/", "/abs//dir")
    val base = parents[(n and 0x7fffffff) % 5]
    val name = "c" + (n and 3) + ".txt"
    val byText = File(base, name)
    val byFile = File(File(base), name)
    val parent: String? = if (n < 0) null else base
    val byNullable = File(parent, name)
    return "<" + byText.path + " " + (byText == byFile) + " " + byNullable.path + " " + byFile.parentFile?.path + ">"
}

fun same(a: Int, b: Int): Boolean = File("p/" + (a and 3)) == File("p//" + (b and 3) + "/")

fun references(n: Int): String {
    val names = listOf("one", "two/" + n, "/three")
    val files = names.map(::File)
    return files.joinToString(",") { it.name + "@" + it.parent }
}
