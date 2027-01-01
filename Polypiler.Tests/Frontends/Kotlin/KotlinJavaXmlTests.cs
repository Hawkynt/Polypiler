using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>org.w3c.dom</c> over <c>javax.xml.parsers</c> in the Kotlin frontend (#2746): what a snippet
/// computes in the interpreter and in C#, with <c>kotlinc</c>'s results as the expected values, and what
/// is refused by name. The fixture <c>JavaXml.kt</c> holds the reading of whole trees against
/// <c>kotlinc</c> and the C# backend.
/// </summary>
[TestFixture]
public sealed class KotlinJavaXmlTests {

  private const string Imports = """
    import java.io.File
    import java.io.IOException
    import java.io.StringReader
    import javax.xml.XMLConstants
    import javax.xml.parsers.DocumentBuilderFactory
    import org.w3c.dom.*
    import org.xml.sax.InputSource
    import org.xml.sax.SAXException
    import org.xml.sax.SAXParseException

    fun parse(xml: String): Document {
      val factory = DocumentBuilderFactory.newInstance()
      factory.setNamespaceAware(false)
      val builder = factory.newDocumentBuilder()
      builder.setEntityResolver { _, _ -> InputSource(StringReader("")) }
      return builder.parse(InputSource(StringReader(xml)))
    }

    """;

  private const string When = "fun f(s: String): String { val n = parse(s).documentElement.firstChild\n return when (n) { null -> \"none\"\n is Element -> \"e\"\n is Text -> \"t\"\n else -> \"o\" } }";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Imports + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", Imports + source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  private static string Run(string source, string text) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [text]));

  // Each pinned with kotlinc 2.4.21 on the JDK 21 parser.
  [TestCase("fun f(s: String): String = parse(s).documentElement.getAttribute(\"zz\") + \"|\" + parse(s).documentElement.hasAttribute(\"zz\")", "<m/>", "|false")]
  [TestCase("fun f(s: String): String = \"\" + parse(s).textContent + \"|\" + parse(s).documentElement.textContent", "<m>a<!--c-->b<x>y</x><![CDATA[c]]></m>", "null|abyc")]
  [TestCase("fun f(s: String): String = \"\" + parse(s).documentElement.childNodes.length", "<m>a<!--c-->b<x>y</x><![CDATA[c]]></m>", "5")]
  [TestCase("fun f(s: String): String = \"\" + parse(s).documentElement.getNodeName() + parse(s).documentElement.getChildNodes().getLength()", "<m><a/></m>", "m1")]
  [TestCase("fun f(s: String): String = \"\" + (parse(s).documentElement.firstChild?.nodeType == Node.TEXT_NODE)", "<m>t</m>", "true")]
  [TestCase("fun f(s: String): String = \"\" + (parse(s).documentElement.firstChild as? Element)?.tagName", "<m>t</m>", "null")]
  [TestCase("fun f(s: String): String = \"\" + (parse(s).documentElement.firstChild as Element?)?.tagName", "<m><a/></m>", "a")]
  [TestCase("fun f(s: String): String = \"\" + (parse(s).documentElement.firstChild is CharacterData) + (parse(s).documentElement.firstChild is Comment)", "<m><!--c--></m>", "truetrue")]
  [TestCase("fun f(s: String): String = \"\" + parse(s).documentElement.isSameNode(parse(s).documentElement)", "<m/>", "false")]
  [TestCase("fun f(s: String): String { val d = parse(s); return \"\" + d.documentElement.isSameNode(d.documentElement) }", "<m/>", "true")]
  [TestCase("fun f(s: String): String { val d = parse(s); d.normalize(); return \"\" + d.documentElement.childNodes.length }", "<m>a&amp;b</m>", "1")]
  [TestCase("fun f(s: String): String = try { parse(s).documentElement.tagName } catch (e: SAXException) { \"SAX\" }", "<m>", "SAX")]
  [TestCase(When, "<m><a/></m>", "e")]
  [TestCase(When, "<m>t</m>", "t")]
  [TestCase(When, "<m><![CDATA[c]]></m>", "t")]
  [TestCase(When, "<m><!--c--></m>", "o")]
  [TestCase(When, "<m/>", "none")]
  [TestCase("fun f(s: String): String = \"\" + (parse(s).documentElement.firstChild as ProcessingInstruction).data + (parse(s).documentElement.firstChild as ProcessingInstruction).target", "<m><?p d?></m>", "dp")]
  public void TheReadOfADocument_IsKotlincs(string source, string text, string expected)
    => Assert.That(Run(source, text), Is.EqualTo(expected));

  private const string Children = "fun f(s: String): String { val l = parse(s).documentElement.childNodes\n return ";

  /// <summary>Scenario: a lambda whose value is <c>as? Element</c> gives null for every other node, which <c>mapNotNull</c> drops and <c>let</c> keeps.</summary>
  [TestCase(Children + "(0 until l.length).mapNotNull { l.item(it) as? Element }.joinToString(\",\") { it.tagName } }", "<m>t<a/><!--c--><b/></m>", "a,b")]
  [TestCase(Children + "(0 until l.length).mapNotNull { l.item(it) as? Element }.joinToString(\",\") { it.tagName } }", "<m>t</m>", "")]
  [TestCase(Children + "(0 until l.length).mapNotNull { l.item(it) as? Element }.joinToString(\",\") { it.tagName } }", "<m/>", "")]
  [TestCase(Children + "l.item(0).let { it as? Element }?.tagName ?: \"none\" }", "<m>t</m>", "none")]
  [TestCase(Children + "l.item(0).let { it as? Element }?.tagName ?: \"none\" }", "<m><a/></m>", "a")]
  public void ALambdaOfASafeCast_KeepsItsNull(string source, string text, string expected)
    => Assert.That(Run(source, text), Is.EqualTo(expected));

  /// <summary>The UTF-8 bytes of a literal read as the JDK reads them: a byte order mark removed, a declaration of UTF-8 in any case accepted.</summary>
  [TestCase("fun f(s: String): String = \"\" + DocumentBuilderFactory.newInstance().newDocumentBuilder().parse(\"\\uFEFF<m>x</m>\".byteInputStream()).documentElement.textContent + s", "x")]
  [TestCase("fun f(s: String): String = \"\" + DocumentBuilderFactory.newInstance().newDocumentBuilder().parse(\"<?xml version=\\\"1.0\\\" encoding=\\\"utf-8\\\"?><m>\\u00e9</m>\".byteInputStream(Charsets.UTF_8)).documentElement.textContent + s", "\u00e9")]
  [TestCase("fun f(s: String): String = \"\" + DocumentBuilderFactory.newInstance().newDocumentBuilder().parse(\"<m a='\\u20ac'/>\".byteInputStream()).documentElement.getAttribute(\"a\") + s", "\u20ac")]
  public void TheBytesOfALiteral_ParseAsTheText(string source, string expected)
    => Assert.That(Run(source, ""), Is.EqualTo(expected));

  private const string Bytes = "fun f(s: String): String = try { \"text \" + DocumentBuilderFactory.newInstance().newDocumentBuilder().parse(s.byteInputStream({0})).documentElement.textContent }"
    + " catch (e: SAXParseException) { \"SAX\" } catch (e: IOException) { \"IO \" + e.message }";

  /// <summary>Scenario: the bytes of a text in each of the six charsets read as the JDK's parser reads them, with or without a mark, as declared or not (<c>tests/fixtures/xml/encodings.jdk.txt</c>).</summary>
  [TestCase("", "<m>\u00e9\u20ac</m>", "text \u00e9\u20ac")]
  [TestCase("Charsets.UTF_8", "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><m>\u00e9\u20ac</m>", "text \u00c3\u00a9\u00e2\u0082\u00ac")]
  [TestCase("Charsets.UTF_8", "<?xml version=\"1.0\" encoding=\"UTF-16\"?><m>a</m>", "SAX")]
  [TestCase("Charsets.UTF_16", "<?xml version=\"1.0\" encoding=\"UTF-16\"?><m>\u00e9\u20ac</m>", "text \u00e9\u20ac")]
  [TestCase("Charsets.UTF_16", "\uFEFF<m>a</m>", "SAX")]
  [TestCase("StandardCharsets.UTF_16BE", "<?xml version=\"1.0\" encoding=\"UTF-16BE\"?><m>\u00e9\u20ac</m>", "text \u00e9\u20ac")]
  [TestCase("Charsets.UTF_16BE", "<m>a</m>", "SAX")]
  [TestCase("Charsets.UTF_16LE", "\uFEFF<m>\u00e9\u20ac</m>", "text \u00e9\u20ac")]
  [TestCase("Charsets.ISO_8859_1", "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><m>\u00e9\u20ac</m>", "text \u00e9?")]
  [TestCase("Charsets.US_ASCII", "<m>\u00e9\u20ac</m>", "text ??")]
  [TestCase("Charsets.UTF_8", "<?xml version=\"1.0\" encoding=\"foo\"?><m>a</m>", "IO foo")]
  public void TheBytesOfAText_AreReadAsTheJdkReadsThem(string charset, string text, string expected) {
    var source = Bytes.Replace("{0}", charset, StringComparison.Ordinal);
    var imports = charset.StartsWith("Standard", StringComparison.Ordinal) ? "import java.nio.charset.StandardCharsets\n" : "";
    var result = KotlinFrontend.Import("Snippet.kt", imports + Imports + source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [text])), Is.EqualTo(expected));
  }

  [Test]
  public void ACastToTheWrongNodeType_ThrowsClassCastException()
    => Assert.That(Run("fun f(s: String): String = try { (parse(s).documentElement.firstChild as Element).tagName } catch (e: ClassCastException) { \"CCE\" }", "<m>t</m>"),
      Is.EqualTo("CCE"));

  [Test]
  public void TheNamespaceOptions_ReadBack() {
    const string source = """
      fun f(s: String): String {
        val factory = DocumentBuilderFactory.newNSInstance()
        val aware = factory.isNamespaceAware
        factory.setNamespaceAware(false)
        return "" + aware + factory.isNamespaceAware + factory.newDocumentBuilder().isNamespaceAware + s
      }
      """;
    Assert.That(Run(source, "!"), Is.EqualTo("truefalsefalse!"));
  }

  /// <summary>Scenario: <c>apply { isNamespaceAware = false }</c> and the property's assignment set the option, as kotlinc runs them.</summary>
  [Test]
  public void TheNamespaceOption_IsSetByApplyAndByTheProperty() {
    const string source = """
      fun f(s: String): String {
        val builder = DocumentBuilderFactory.newNSInstance().apply { isNamespaceAware = false }.newDocumentBuilder()
        val factory = DocumentBuilderFactory.newInstance()
        factory.isNamespaceAware = true
        val applied = factory.apply { isNamespaceAware = isNamespaceAware }.newDocumentBuilder().apply { setErrorHandler(null) }
        return "" + builder.isNamespaceAware + applied.isNamespaceAware + s
      }
      """;
    Assert.That(Run(source, "!"), Is.EqualTo("falsetrue!"));
  }

  /// <summary>Scenario: the set-up of a parser in MediaDroid's <c>ScriptFallback.families</c>, its features under <c>runCatching</c> in an <c>apply</c>, reads the bytes of a text as kotlinc runs it.</summary>
  [TestCase("<familyset><family lang=\"ja\"/></familyset>", "familyset1")]
  [TestCase("<!DOCTYPE familyset><familyset/>", "none")]
  [TestCase("<familyset>", "none")]
  public void TheParserOfScriptFallback_ReadsTheBytesOfAText(string text, string expected) {
    const string source = """
      fun f(xml: String): String = runCatching {
        val factory = DocumentBuilderFactory.newInstance().apply {
          isNamespaceAware = false
          runCatching { setFeature(XMLConstants.FEATURE_SECURE_PROCESSING, true) }
          runCatching { setFeature("http://apache.org/xml/features/disallow-doctype-decl", true) }
        }
        val root = factory.newDocumentBuilder().parse(xml.byteInputStream()).documentElement
        root.tagName + root.childNodes.length
      }.getOrDefault("none")
      """;
    Assert.That(Run(source, text), Is.EqualTo(expected));
  }

  /// <summary>
  /// Scenario: a malformed text without an error handler throws and writes nothing, where the JDK's
  /// default handler writes a line <c>[Fatal Error] :line:column: message</c> to standard error first
  /// (a known difference, <c>docs/reference/xml.md</c>).
  /// </summary>
  [Test]
  public void AMalformedText_WritesNothing() {
    var module = Import("""
      fun f(s: String): String {
        val builder = DocumentBuilderFactory.newInstance().newDocumentBuilder()
        builder.setErrorHandler(null)
        return try { builder.parse(s.byteInputStream()).documentElement.tagName } catch (e: SAXParseException) { "SAX" }
      }
      """);
    // The call runs without a sink for the console: a write would fail it.
    var effects = IrEffectQuery.Of(module, "f");
    var console = effects.Writes.Contains(IrResources.Of(IrResourceKind.ConsoleOut)) || effects.Writes.Contains(IrResources.Of(IrResourceKind.ConsoleErr));
    Assert.That((PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", ["<m>"])), console), Is.EqualTo(("SAX", false)));
  }

  /// <summary>Scenario: Xerces' disallow-doctype-decl fails the parse of a document with a document type declaration, and clearing it lets the document through (<c>tests/fixtures/xml/more.jdk.txt</c>).</summary>
  [TestCase("<!DOCTYPE m><m/>", true, "SAX")]
  [TestCase("<m/>", true, "m")]
  [TestCase("<!DOCTYPE m><m/>", false, "m")]
  public void TheDocumentType_IsRefused_WhereTheFeatureSaysSo(string text, bool disallowed, string expected) {
    var source = $$"""
      fun f(s: String): String {
        val factory = DocumentBuilderFactory.newInstance()
        factory.setFeature("http://apache.org/xml/features/disallow-doctype-decl", true)
        factory.setFeature("http://apache.org/xml/features/disallow-doctype-decl", {{(disallowed ? "true" : "false")}})
        return try { factory.newDocumentBuilder().parse(InputSource(StringReader(s))).documentElement.tagName } catch (e: SAXParseException) { "SAX" }
      }
      """;
    Assert.That(Run(source, text), Is.EqualTo(expected));
  }

  /// <summary>
  /// Without the resolver the JDK fetches an external DTD, and fails with the I/O exception of the fetch
  /// where it cannot; nothing is ever fetched here, so the parse fails with a <c>SAXParseException</c>,
  /// a known difference (docs/reference/xml.md). A document without one parses as with the resolver.
  /// </summary>
  [Test]
  public void WithoutTheEntityResolver_AnExternalDtdFailsTheParse() {
    const string source = """
      fun f(s: String): String {
        val builder = DocumentBuilderFactory.newInstance().newDocumentBuilder()
        builder.setEntityResolver(null)
        return try { builder.parse(InputSource(StringReader(s))).documentElement.tagName } catch (e: SAXParseException) { "SAX" }
      }
      """;
    Assert.That(Run(source, "<!DOCTYPE m SYSTEM \"http://example.invalid/x.dtd\"><m/>"), Is.EqualTo("SAX"));
    Assert.That(Run(source, "<m/>"), Is.EqualTo("m"));
  }

  private const string Lists = """
    data class Held(val list: NodeList?, val n: Int)
    fun NodeList.many(): String = "list" + length
    fun List<Node>.many(): String = "nodes" + size
    fun kinds(s: String): List<Node> {
      val document = parse(s)
      val root = document.documentElement
      val nodes = arrayListOf<Node>(document, document.doctype!!, root)
      for (i in 0 until root.childNodes.length) nodes.add(root.childNodes.item(i)!!)
      return nodes
    }

    """;

  // Each pinned with kotlinc 2.4.21 on the JDK 27 parser: the list of a node's children is one object for each node, that of the texts,
  // CDATA sections, comments and processing instructions one empty list for all of them, and every getElementsByTagName a new one.
  [TestCase("val k = kinds(s); return k.joinToString(\",\") { a -> k.joinToString(\"\") { if (a.childNodes == it.childNodes) \"1\" else \"0\" } }", "100000000,010000000,001000000,000111100,000111100,000111100,000111100,000000010,000000001")]
  [TestCase("val k = kinds(s); return k.joinToString(\",\") { a -> k.joinToString(\"\") { if (a.childNodes === it.childNodes) \"1\" else \"0\" } }", "100000000,010000000,001000000,000111100,000111100,000111100,000111100,000000010,000000001")]
  [TestCase("val r = parse(s).documentElement; return \"\" + (r.getElementsByTagName(\"e\") == r.getElementsByTagName(\"e\")) + (r.getElementsByTagName(\"e\") != r.childNodes)", "falsetrue")]
  [TestCase("val l = parse(s).documentElement.getElementsByTagName(\"e\"); return \"\" + (l == l) + (l === l)", "truetrue")]
  [TestCase("val r = parse(s).documentElement; val l: NodeList? = r.childNodes; val z: NodeList? = null; return \"\" + (l == r.childNodes) + (l == z) + (z == z) + z?.length", "truefalsetruenull")]
  [TestCase("val k = kinds(s); return \"\" + (Held(k[2].childNodes, 1) == Held(k[2].childNodes, 1)) + (Held(k[7].childNodes, 1) == Held(k[8].childNodes, 1)) + (Held(null, 1) == Held(k[7].childNodes, 1))", "truefalsefalse")]
  [TestCase("val k = kinds(s); return \"\" + ((k[7].childNodes to 1) == (k[8].childNodes to 1)) + ((k[7].childNodes to 1) == (k[7].childNodes to 1))", "falsetrue")]
  [TestCase("val k = kinds(s); val l = listOf(k[0].childNodes, k[7].childNodes); return \"\" + l.indexOf(k[7].childNodes) + (k[8].childNodes in l) + (l == listOf(k[0].childNodes, k[8].childNodes))", "1falsefalse")]
  [TestCase("val k = kinds(s); return k.many() + k[2].childNodes.many()", "nodes9list6")]
  public void ANodeList_IsNoListOfNodes_AndIsEqualToItselfAlone(string body, string expected)
    => Assert.That(Run(Lists + "fun f(s: String): String { " + body + " }", "<!DOCTYPE m [<!ELEMENT z ANY>]><m><!--c-->t<![CDATA[u]]><?p q?><e/><g/></m>"), Is.EqualTo(expected));

  [Test]
  public void ANodeListOfTheProgram_IsItsOwn()
    => Assert.That(Run("class NodeList(val n: Int)\nfun f(s: String): String = \"\" + NodeList(3).n + parse(s).documentElement.childNodes.length", "<m>t</m>"), Is.EqualTo("31"));

  [Test, NonParallelizable]
  public void TheCSharp_ReadsTheSameTree() {
    const string source = """
      fun f(s: String): String {
        val root = parse(s).documentElement
        val all = root.getElementsByTagName("*")
        return root.tagName + all.length + root.getAttribute("a") + root.textContent + (root.firstChild is Text)
      }
      """;
    var module = Import(source);
    var generated = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    foreach (var text in new[] { "<m a=\"1\">x<b>y</b></m>", "<m/>" }) {
      var call = new PrototypeCall("f", [text]);
      Assert.That(generated.Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
    }

    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", ["<m a=\"1\">x<b>y</b></m>"])), Is.EqualTo("m11xytrue"));
  }

  [TestCase("fun f(e: SAXParseException): Int = e.lineNumber", "the member 'lineNumber' of a SAXException")]
  [TestCase("fun f(e: SAXParseException): Int = e.getColumnNumber()", "the member 'getColumnNumber' of a SAXException")]
  [TestCase("fun f(e: SAXException): String? = e.message", "the member 'message' of a SAXException")]
  [TestCase("fun f(s: String): Int { val m = HashMap<NodeList, Int>(); m[parse(s).childNodes] = 1; return m.size }", "of keys of the type NodeList")]
  [TestCase("fun f(s: String): Int = parse(s).childNodes.size", "the member 'size' of org.w3c.dom")]
  [TestCase("fun f(s: String): Int = parse(s).documentElement.attributes.length", "the member 'attributes' of org.w3c.dom.Node")]
  [TestCase("fun f(s: String): String? = parse(s).documentElement.localName", "the names of namespaces are not modelled")]
  [TestCase("fun f(s: String) { val d = parse(s); d.documentElement.appendChild(d.createElement(\"x\")) }", "the member 'appendChild' of org.w3c.dom changes a document")]
  [TestCase("fun f(s: String) { parse(s).documentElement.setAttribute(\"a\", \"b\") }", "the member 'setAttribute' of org.w3c.dom changes a document")]
  [TestCase("fun f(s: String): String = parse(s).documentElement.getAttributeNS(\"u\", \"a\")", "the member 'getAttributeNS' of org.w3c.dom")]
  [TestCase("fun f(s: String): String = parse(s).documentElement.lookupNothing()", "the member 'lookupNothing' of org.w3c.dom is outside the imported subset")]
  [TestCase("fun f(s: String): String = DocumentBuilderFactory.newInstance().newDocumentBuilder().parse(File(s)).nodeName", "DocumentBuilder.parse of anything but InputSource(StringReader(text))")]
  [TestCase("fun f(s: String): String = DocumentBuilderFactory.newInstance().newDocumentBuilder().parse(s).nodeName", "DocumentBuilder.parse of anything but InputSource(StringReader(text))")]
  [TestCase("fun f(s: String): String = DocumentBuilderFactory.newInstance().newDocumentBuilder().parse(s.byteInputStream(Charsets.UTF_32)).nodeName", "the bytes of a charset but US-ASCII, ISO-8859-1, UTF-8, UTF-16, UTF-16BE and UTF-16LE")]
  [TestCase("fun f(s: String): String = DocumentBuilderFactory.newInstance().newDocumentBuilder().parse(s.byteInputStream(java.nio.charset.Charset.forName(\"UTF-8\"))).nodeName", "the bytes of a charset but US-ASCII")]
  [TestCase("fun f() { DocumentBuilderFactory.newInstance().setFeature(\"http://apache.org/xml/features/nonvalidating/load-external-dtd\", true) }", "a feature of DocumentBuilderFactory but XMLConstants.FEATURE_SECURE_PROCESSING and disallow-doctype-decl")]
  [TestCase("fun f(s: String): String = DocumentBuilderFactory.newInstance().run { newDocumentBuilder() }.parse(s).nodeName", "run of a DocumentBuilderFactory, whose lambda sees its receiver as this")]
  [TestCase("fun f() { DocumentBuilderFactory.newInstance().setValidating(true) }", "setValidating of anything but the default")]
  [TestCase("fun f() { DocumentBuilderFactory.newInstance().setSchema(null) }", "the member 'setSchema' of javax.xml.parsers.DocumentBuilderFactory")]
  [TestCase("fun f() { DocumentBuilderFactory.newInstance().newDocumentBuilder().setEntityResolver { _, _ -> null } }", "an entity resolver but")]
  [TestCase("fun f() { DocumentBuilderFactory.newInstance().newDocumentBuilder().reset() }", "the member 'reset' of javax.xml.parsers.DocumentBuilder")]
  [TestCase("fun f(): Boolean = DocumentBuilderFactory.newInstance().isValidating", "the member 'isValidating' of javax.xml.parsers.DocumentBuilderFactory")]
  [TestCase("fun f() { DocumentBuilderFactory.newInstance(\"a\", null) }", "DocumentBuilderFactory.newInstance of 2 arguments")]
  [TestCase("fun f(): Short = Node.ENTITY_NOTHING", "the member 'ENTITY_NOTHING' of org.w3c.dom.Node")]
  [TestCase("fun f(): String = XMLConstants.XML_NS_URI", "the member 'XML_NS_URI' of javax.xml.XMLConstants")]
  [TestCase("fun f(x: Int): Boolean = x is Element", "a test of an Int for the node type 'Element'")]
  [TestCase("fun f(x: Int): Element = x as Element", "a cast of an Int to the node type 'Element'")]
  public void WhatTheSubsetDoesNotHave_IsRefusedByName(string source, string message)
    => Assert.That(Diagnostics(source), Does.Contain(message));

  [Test]
  public void TheNodeKindConstants_AreTheDoms()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import("fun f(): String = \"\" + Node.ATTRIBUTE_NODE + Node.ENTITY_REFERENCE_NODE + Node.ENTITY_NODE + Node.DOCUMENT_TYPE_NODE + Node.DOCUMENT_FRAGMENT_NODE + Node.NOTATION_NODE + Node.DOCUMENT_NODE"), new PrototypeCall("f", [])),
      Is.EqualTo("2561011129"));

  [Test]
  public void WithoutTheImports_TheNamesKeepTheirOwnMeaning() {
    var result = KotlinFrontend.Import("Snippet.kt", "class Node(val nodeName: String)\nfun f(): String = Node(\"x\").nodeName");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == Core.DiagnosticSeverity.Error), Is.Empty);
    Assert.That(KotlinFrontend.Import("Snippet.kt", "fun f(e: Element): String = e.tagName").Diagnostics.Single().Message, Is.EqualTo("the type 'Element' is outside the imported subset"));
  }

  [Test]
  public void ADeclaredSaxException_IsTheProgramsOwn() {
    var source = "import javax.xml.parsers.DocumentBuilderFactory\nclass SAXException(message: String) : Exception(message)\nfun f(): String = try { throw SAXException(\"mine\") } catch (e: SAXException) { e.message ?: \"\" }";
    var module = KotlinFrontend.Import("Snippet.kt", source).Module!;
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [])), Is.EqualTo("mine"));
  }

}
