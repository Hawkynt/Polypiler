// Kotlin's regular expressions of constant patterns with Java's meaning (#2698): each construct of the
// subset, each member, IGNORE_CASE and (?i), Java's $ and line terminators, empty matches, surrogate
// pairs, a Regex in a property and in a list. The shapes of AgeRating, SubtitleText and LibraryScanner.
// Written for this repository.
package regexes

// The tree of the parser writes a string as it is: the line breaks it would read back as others are made here.
private val cr = "" + 13.toChar()
private val nel = "" + 0x85.toChar()

private val samples = listOf(
    "", "FSK 16", "ab 12", "PG-13", "rated pg", "TV-MA", "a.b__c", " a b ", "x\n", "a${cr}\n", "a$cr", "a$nel",
    "a\n\n", "abc", "Season 03", "s01e02 title", "1x264", "\uD83D\uDE00a", "éx", "{\\an8}Hi{\\i1}there",
    "0,0,Default,,0,0,0,,Text {\\p1}m 0 0{\\p0} end", "Kelvin \u212A k K", "\u017F S s \u0130 i \u0131 I \u00DF", "ab\tcd\u000Bef", "AB 7 ab 8"
)

private fun all(i: Int, f: (String) -> String): String = samples.filterIndexed { index, _ -> index >= ((i % 3) + 3) % 3 }.joinToString(" ") { f(it) }

private fun show(text: String?): String = if (text == null) "null" else "<" + text.replace("\n", "\\n").replace(cr, "\\r") + ">"

class Subtitles {
    private val fields = Regex("""^\d+,-?\d+,[^,]*,[^,]*,-?\d+,-?\d+,-?\d+,[^,]*,""")
    private val drawing = Regex("""\{[^}]*\\p[1-9][^}]*}.*?(\{[^}]*\\p0[^}]*}|$)""")
    private val tags = Regex("""\{[^}]*}""")

    fun fromAssEvent(event: String): String {
        val text = event.replaceFirst(fields, "")
        return text.replace(drawing, "").replace(tags, "").replace("\\N", "\n").replace("\\h", " ")
            .lines().joinToString("\n") { it.trim() }.trim()
    }
}

fun subtitle(i: Int): String = all(i) { show(Subtitles().fromAssEvent(it)) }

fun minAge(i: Int): String = all(i) { minAgeOf(it) }

private fun minAgeOf(sample: String): String {
    val text = sample.trim().uppercase()
    Regex("\\bFSK\\D*(\\d{1,2})").find(text)?.let { return show(it.groupValues[1]) }
    Regex("\\bAB\\s*(\\d{1,2})\\b").find(text)?.let { return show(it.groupValues[1]) }
    return when {
        Regex("^NC-?17$").matches(text) -> "18"
        Regex("^(RATED\\s+)?PG-?13$").matches(text) -> "13"
        Regex("^(RATED\\s+)?PG$").matches(text) -> "6"
        Regex("^TV-?(Y7(?:-FV)?|Y|G|PG|14|MA)$").containsMatchIn(text) -> "tv"
        else -> "none"
    }
}

fun cleaned(i: Int): String = all(i) { cleanedOf(it) }

private fun cleanedOf(sample: String): String = show(sample.replace(Regex("[._\\-]+"), " ").replace(Regex("\\s{2,}"), " ").trim())

fun parts(i: Int): String = all(i) { partsOf(it) }

private fun partsOf(sample: String): String = "<" + sample.split(Regex("\\s+")).joinToString("|") + ">"

fun emptyParts(i: Int): String = all(i) { emptyPartsOf(it) }

private fun emptyPartsOf(sample: String): String = "<" + sample.split(Regex("")).size + " " + sample.replace(Regex("x*"), "-").length + ">"

fun season(i: Int): String = all(i) { seasonOf(it) }

private fun seasonOf(sample: String): String {
    val seasonDirName = Regex("(?i)^season[ ._-]*(\\d+)$")
    return show(seasonDirName.find(sample)?.groupValues?.get(1))
}

fun episode(i: Int): String = all(i) { episodeOf(it) }

private fun episodeOf(sample: String): String {
    val episodeToken = Regex("(?i)\\b(?:s\\d{1,2}[ ._-]?e\\d{1,3}|\\d{1,2}x(?!26[456]\\b)\\d{1,3})\\b")
    val match = episodeToken.find(sample) ?: return "none"
    return show(match.value) + " " + match.range.first + ".." + match.range.last
}

fun ends(i: Int): String = all(i) { endsOf(it) }

private fun endsOf(sample: String): String {
    val s = sample
    return "<" + Regex("a$").containsMatchIn(s) + " " + Regex("a\\r$").containsMatchIn(s) + " " + Regex("a\\Z").containsMatchIn(s) +
        " " + Regex("a\\z").containsMatchIn(s) + " " + Regex("^a$").matches(s) + " " + Regex(".+").find(s)?.value?.length + ">"
}

fun cases(i: Int): String = all(i) { casesOf(it) }

private fun casesOf(sample: String): String {
    val s = sample
    return "<" + Regex("k", RegexOption.IGNORE_CASE).findAll(s).count() + " " + "k".toRegex().findAll(s).count() +
        " " + Regex("(?i:a)b").containsMatchIn(s) + " " + Regex("((?i)a)b").findAll(s).map { it.value }.joinToString(",") +
        " " + Regex("[^a-c]", RegexOption.IGNORE_CASE).findAll(s).count() + " " + Regex("s", RegexOption.IGNORE_CASE).findAll(s).count() +
        " " + Regex("[h-j]", RegexOption.IGNORE_CASE).findAll(s).count() + " " + Regex("(?i)[s]|(?i)i").findAll(s).count() +
        " " + Regex("(?-i)s", RegexOption.IGNORE_CASE).findAll(s).count() + ">"
}

fun units(i: Int): String = all(i) { unitsOf(it) }

private fun unitsOf(sample: String): String {
    val s = sample
    return "<" + s.replace(Regex("."), "x").length + " " + s.replace(Regex("[^a]"), "x").length + " " + s.replace(Regex("\\D"), "y").length +
        " " + Regex("\\bx").findAll(s).count() + " " + s.replace(Regex("\\s"), "_").length + ">"
}

fun groups(i: Int): String = all(i) { groupsOf(it) }

private fun groupsOf(sample: String): String {
    val r = Regex("(a)|(b)(c)?")
    return "<" + r.findAll(sample).joinToString(";") { m -> m.groupValues.joinToString(",") + "@" + m.range.first } + ">"
}

fun whole(i: Int): String = all(i) { wholeOf(it) }

private fun wholeOf(sample: String): String {
    val patterns = listOf(Regex("\\d+"), Regex("[a-z]+"), Regex("a|ab"))
    val s = sample
    return "<" + patterns.joinToString(" ") { show(it.matchEntire(s)?.groupValues?.get(0)) + it.matches(s) } + " " + s.matches(Regex("a|abc")) +
        " " + s.contains(Regex("\\d")) + ">"
}

fun escapes(i: Int): String = all(i) { escapesOf(it) }

private fun escapesOf(sample: String): String {
    val s = sample
    return "<" + show(s.replaceFirst(Regex("\\{\\\\(\\w+)\\}"), "\\[")) + " " + Regex("\\t|\\x0B|\\u00E9|\\0101").findAll(s).count() + ">"
}
