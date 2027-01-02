// org.w3c.dom over javax.xml.parsers (#2746): the parse MediaDroyd's NfoXml does - secure processing
// asked for, namespaces off, every external entity read as an empty text - and the reading of the tree
// it builds: every kind of node, entities merged into the text around them, whitespace kept, the
// defaults and the normalisation of attributes a DTD declares, the ends of lines, the nodes around a
// node, getElementsByTagName, the tests and casts of node types, and the SAXParseException of a
// malformed text, and the bytes of a text in the six charsets every JDK has, read by their mark and
// the encoding they declare, as MediaDroyd's ScriptFallback reads fonts.xml. Written for this repository.
package javaxml

import java.io.IOException
import java.io.StringReader
import javax.xml.XMLConstants
import javax.xml.parsers.DocumentBuilderFactory
import org.w3c.dom.Document
import org.w3c.dom.Element
import org.w3c.dom.Node
import org.w3c.dom.NodeList
import org.w3c.dom.Text
import org.xml.sax.InputSource
import org.xml.sax.SAXException
import org.xml.sax.SAXParseException
import java.nio.charset.StandardCharsets

// The tree of the parser writes a string as it is: the line breaks it would read back as others are made here.
private val cr = "" + 13.toChar()
private val lf = "" + 10.toChar()
private val tab = "" + 9.toChar()

private val documents = listOf(
    "<m>$lf <t a=\"1\"> Heat &amp; &#x41;x</t><!--c--><?pi d?><![CDATA[z<]]>q$lf</m>",
    "<!DOCTYPE m [<!ENTITY e \"EE\">]><m>a&e;b</m>",
    "<m>a$cr${lf}b${cr}c$lf</m>",
    "<!DOCTYPE m SYSTEM \"http://example.invalid/x.dtd\"><m/>",
    "<a:b>x</a:b>",
    "",
    "<movie><title></movie>",
    "\uFEFF<m>x</m>",
    "<m>&#0;</m>",
    "<?xml version=\"1.0\"?><!--c--><m xml:space=\"preserve\"> <a> </a></m><!--d-->",
    "<m>&#x1F600;</m>",
    "<m/><n/>"
)

private fun pick(i: Int, from: List<String>): String = from[((i % from.size) + from.size) % from.size]

private fun show(text: String?): String = if (text == null) "null" else "<" + text.replace(lf, "\\n").replace(cr, "\\r").replace(tab, "\\t") + ">"

fun parse(xml: String, namespaces: Boolean): Document {
    val factory = DocumentBuilderFactory.newInstance()
    runCatching { factory.setFeature(XMLConstants.FEATURE_SECURE_PROCESSING, true) }
    factory.setNamespaceAware(namespaces)
    val builder = factory.newDocumentBuilder()
    builder.setEntityResolver { _, _ -> InputSource(StringReader("")) }
    builder.setErrorHandler(null)
    return builder.parse(InputSource(StringReader(xml)))
}

private fun dump(node: Node, depth: Int): String {
    var out = " ".repeat(depth) + node.nodeType + " " + node.nodeName + " " + show(node.nodeValue) + "|"
    val children: NodeList = node.childNodes
    for (i in 0 until children.length) {
        val child = children.item(i)
        out += dump(child, depth + 1)
    }
    return out
}

fun tree(i: Int): String = try {
    dump(parse(pick(i, documents), false), 0)
} catch (e: SAXParseException) {
    "SAXParseException"
}

fun namespaced(i: Int): String = try {
    parse(pick(i, listOf("<a:b>x</a:b>", "<a:b xmlns:a=\"urn:a\">x</a:b>", "<m a:x=\"1\"/>")), true).documentElement.tagName
} catch (e: SAXException) {
    "SAXException"
}

fun Element.childText(name: String): String? {
    val nodes = childNodes
    for (i in 0 until nodes.length) {
        val node = nodes.item(i)
        if (node is Element && node.tagName == name) {
            val text = node.textContent?.trim()
            if (!text.isNullOrEmpty()) return text
        }
    }
    return null
}

fun Element.childElements(name: String): List<Element> {
    val nodes = childNodes
    val result = ArrayList<Element>()
    for (i in 0 until nodes.length) {
        val node = nodes.item(i)
        if (node is Element && node.tagName == name) result.add(node)
    }
    return result
}

private val nfos = listOf(
    "<movie version=\"2\">$lf  <title> Heat </title>$lf  <title>Second</title>$lf  <uniqueid type=\"imdb\">tt0113277</uniqueid>$lf  <uniqueid type=\"tmdb\"> 949 </uniqueid>$lf</movie>",
    "<episodedetails><title>  </title><title>Pilot</title><uniqueid>1</uniqueid></episodedetails>",
    "<tvshow/>"
)

fun nfo(i: Int): String {
    val root = parse(pick(i, nfos), false).documentElement ?: throw IllegalArgumentException("no root")
    val ids = root.childElements("uniqueid").map { it.getAttribute("type") + "=" + it.textContent?.trim() }
    return root.tagName + "|" + root.childText("title") + "|" + root.childText("missing") + "|" + ids + "|" + root.getAttribute("none").length + "|" + root.hasAttribute("version")
}

private val attributed = listOf(
    "<!DOCTYPE m [<!ATTLIST m d CDATA \"dv\" f (x|y) \"y\" t NMTOKENS #IMPLIED>]><m a=\"x${tab}y${lf}z$cr${lf}w\" b=\"&#9;&#10;&#13;\" t=\"  a   b \"/>",
    "<m/>",
    "<m a=\"\" b='q&amp;r'/>"
)

fun attributes(i: Int): String {
    val root = parse(pick(i, attributed), false).documentElement
    return listOf("a", "b", "d", "f", "t", "zz").joinToString(",") { it + "=" + show(root.getAttribute(it)) + root.hasAttribute(it) } + "|" + root.hasAttributes()
}

fun texts(i: Int): String {
    val document = parse(pick(i, listOf("<!DOCTYPE m><m>a<!--c-->b<x>y<?p q?></x><![CDATA[c]]></m>", "<m/>", "<m><!--only--></m>")), false)
    val root = document.documentElement
    return show(document.textContent) + "|" + show(root.textContent) + "|" + show(root.firstChild?.textContent) + "|" + (document.doctype == null)
}

fun walk(i: Int): String {
    val document = parse(pick(i, listOf("<m><a/>t<b><c/></b></m>", "<m/>", "<m>only</m>")), false)
    val root = document.documentElement
    val first = root.firstChild
    val last = root.lastChild
    return "" + first?.nodeName + "," + last?.nodeName + "," + first?.nextSibling?.nodeName + "," + last?.previousSibling?.nodeName +
        "," + first?.previousSibling?.nodeName + "," + last?.nextSibling?.nodeName + "," + root.parentNode?.nodeName +
        "," + document.parentNode?.nodeName + "," + root.ownerDocument?.nodeName + "," + document.ownerDocument?.nodeName +
        "," + first?.ownerDocument?.nodeType + "," + root.hasChildNodes() + "," + first?.hasChildNodes() +
        "," + root.childNodes.item(-1)?.nodeName + "," + root.childNodes.item(root.childNodes.length)?.nodeName +
        "," + root.childNodes.item(root.childNodes.length - 1)?.nodeName
}

fun tags(i: Int): String {
    val document = parse(pick(i, listOf("<r><a><b>1</b><c><b>2</b></c></a><b>3<b>4</b></b></r>", "<b/>", "<r>x</r>")), false)
    val all = document.getElementsByTagName("*")
    val named = document.documentElement.getElementsByTagName("b")
    val names = (0 until all.length).map { all.item(it)!!.nodeName }
    val texts = (0 until named.length).map { named.item(it)!!.textContent ?: "null" }
    return "" + names + "|" + texts + "|" + document.getElementsByTagName("none").length
}

fun kinds(i: Int): String {
    val root = parse(pick(i, listOf("<m><a/>t<![CDATA[c]]><!--x--><?p d?></m>", "<m>t</m>")), false).documentElement
    val nodes = root.childNodes
    val out = ArrayList<String>()
    for (index in 0 until nodes.length) {
        val node = nodes.item(index)
        val kind = when (node.nodeType) {
            Node.ELEMENT_NODE -> "element"
            Node.TEXT_NODE -> "text"
            Node.CDATA_SECTION_NODE -> "cdata"
            Node.COMMENT_NODE -> "comment"
            Node.PROCESSING_INSTRUCTION_NODE -> "pi"
            else -> "other"
        }
        out.add(kind + ":" + (node is Element) + ":" + (node is Text) + ":" + (node !is Element) + ":" + (node as? Element)?.tagName)
    }
    return out.joinToString(",")
}

fun cast(i: Int): String {
    val first = parse(pick(i, listOf("<m><a/></m>", "<m>t</m>")), false).documentElement.firstChild
    return try {
        (first as Element).tagName
    } catch (e: ClassCastException) {
        "ClassCastException"
    }
}

fun caught(i: Int): String = try {
    parse(pick(i, listOf("<m>", "<m/>")), false).documentElement.tagName
} catch (e: Exception) {
    "" + (e is SAXParseException) + ":" + (e is SAXException)
}

private val declared = listOf("", "UTF-8", "ISO-8859-1", "US-ASCII", "UTF-16", "UTF-16LE", "latin1", "foo")

fun encoded(i: Int): String {
    val factory = DocumentBuilderFactory.newInstance().apply {
        isNamespaceAware = false
        runCatching { setFeature("http://apache.org/xml/features/disallow-doctype-decl", true) }
    }
    val builder = factory.newDocumentBuilder()
    builder.setErrorHandler(null)
    val declaration = pick(i / 4, declared)
    val head = (if (i % 2 == 1) "\uFEFF" else "") + (if (declaration.isEmpty()) "" else "<?xml version=\"1.0\" encoding=\"" + declaration + "\"?>")
    val text = head + "<m>\u00e9\u20ac</m>"
    return try {
        val document = when (((i / 2) % 4 + 4) % 4) {
            0 -> builder.parse(text.byteInputStream())
            1 -> builder.parse(text.byteInputStream(Charsets.UTF_16))
            2 -> builder.parse(text.byteInputStream(StandardCharsets.UTF_16LE))
            else -> builder.parse(text.byteInputStream(Charsets.ISO_8859_1))
        }
        val content = document.documentElement.textContent ?: "null"
        content.map { it.code }.joinToString(",")
    } catch (e: SAXParseException) {
        "SAXParseException"
    } catch (e: IOException) {
        "IOException " + e.message
    }
}
