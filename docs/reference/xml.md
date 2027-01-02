# XML

**Status:** implemented for the prototype: the IR, the Kotlin frontend (`org.w3c.dom` over
`javax.xml.parsers`), the C# backend from .NET Framework 4.6 on ([#2746](https://github.com/Hawkynt/Polypiler/issues/2746))
and the Go backend ([#4861](https://github.com/Hawkynt/Polypiler/issues/4861)).

A text parsed into a tree that never changes, and the reads of that tree. The IR names its operations
after the concepts of the DOM (document, node, kind, name, value, parent, children, attributes) and
after no library's classes; each frontend lowers its own library onto them, each backend writes them
with its platform's parser. `IrXml` (`Polypiler.Core.IR/Xml`) holds the types and typing rules,
`XmlRuntime` the meaning the interpreter runs.

## Types

| Type | What it is |
| --- | --- |
| `xml.document` | a parsed document, which knows whether its parse failed |
| `xml.node` | a node of one document; it belongs to its document, so no node of one is read through another |

Both are classes of the library that no module declares. A node is made once: reading the same child
twice gives the same object, so reference equality is node identity.

## Operations

| Operation | Signature | Rule |
| --- | --- | --- |
| `XmlParse` | `(str text, i32 options) → xml.document` | the text parsed; a malformed text gives a document that `XmlFailed`. It reads nothing but its text, yet allocates a document of its own: two parses of one text never share a node, so no pass merges or drops one as side-effect free |
| `XmlParseEncoded` | `(str text, i32 charset, i32 options) → xml.document` | the bytes of the text in a charset, read back as the JDK's parser reads bytes ([Bytes](#bytes)); traps `ArgumentOutOfRange` for a charset outside the six |
| `XmlRefusedEncoding` | `xml.document → str` | the encoding the bytes declared where it is none of the six, and the parse failed for it; empty otherwise |
| `XmlFailed` | `xml.document → bool` | whether the parse failed; a failed document's root has no children |
| `XmlRoot` | `xml.document → xml.node` | the document node, kind 9, name `#document` |
| `XmlKind` | `xml.node → i32` | the DOM's `nodeType`: 1 element, 3 text, 4 CDATA section, 7 processing instruction, 8 comment, 9 document, 10 document type |
| `XmlName` | `xml.node → str` | the DOM's `nodeName`: the qualified name as written of an element, a processing instruction's target, a doctype's name, `#text`, `#cdata-section`, `#comment`, `#document` |
| `XmlValue` | `xml.node → str` | the characters of a text, CDATA section, comment or processing instruction; empty for every other kind |
| `XmlParent` | `xml.node → xml.node?` | the parent; none for the document node |
| `XmlChildCount` | `xml.node → i32` | the number of children |
| `XmlChild` | `(xml.node, i32) → xml.node` | a child by index in document order; traps `IndexOutOfRange` outside `[0, count)` |
| `XmlAttributeCount` | `xml.node → i32` | the number of attributes of an element, 0 for any other node |
| `XmlAttributeName` | `(xml.node, i32) → str` | an attribute's qualified name as written; traps outside the attributes |
| `XmlAttributeValue` | `(xml.node, i32) → str` | an attribute's normalised value; traps outside the attributes |

The options of `XmlParse` are bits. `Namespaces` (1) binds the prefixes of names: an element or
attribute whose prefix no `xmlns` declares fails the parse; without it a colon is a character of the
name like any other. `ExternalEntitiesEmpty` (2) reads every external entity and external DTD as an
empty text; without it a document that refers to one fails the parse. Nothing is ever fetched.
`DoctypeRefused` (4) fails the parse of a document with a document type declaration, as Xerces'
`disallow-doctype-decl` does.

## Bytes

`XmlParseEncoded` writes the text in a charset and reads the bytes back as the JDK's parser reads an
`InputStream`; every case is pinned with kotlinc in `tests/fixtures/xml/encodings.jdk.txt` and
`more.jdk.txt`, the program that made each at its head. The charsets are the six every JDK has:
UTF-8 (1), UTF-16 (2, big-endian after the mark FE FF), UTF-16BE (3), UTF-16LE (4), ISO-8859-1 (5)
and US-ASCII (6).

- Writing: a character a charset lacks, a lone surrogate or a whole pair among them, is one `?`; in UTF-16 it is U+FFFD.
- The encoding of the bytes: EF BB BF is UTF-8 and is removed, FE FF and FF FE are UTF-16 in big- and
  little-endian order and are removed, `00 3C 00 3F` and `3C 00 3F 00` are UTF-16 without a mark;
  anything else is read as UTF-8 until the declaration says otherwise.
- The declaration: bytes in UTF-16 take `UTF-16` or their own order, and any other of the six fails
  the parse; other bytes take UTF-8, ISO-8859-1 and US-ASCII, read by the one declared (the UTF-8 of
  `é` declared ISO-8859-1 reads as `Ã©`), and a declared UTF-16 fails the parse. Names are read
  whatever their case, with the aliases `UTF8`, `latin1` and `ASCII`.
- These fail the parse: a byte above 0x7F in US-ASCII, malformed UTF-8, a second mark, UTF-16 without
  a mark that does not start with `<?`.
- A declared encoding outside the six is refused: the document fails with its name in
  `XmlRefusedEncoding`. The JDK throws `UnsupportedEncodingException` for a name it does not know, and
  decodes one it knows (`windows-1252`) or, in bytes of UTF-16, fails the parse; the refusal is the
  same error for every such name, never a text read by another charset.

## The tree

The parse reads a document as the JDK's parser (Xerces) does, every case below pinned with kotlinc, and with the
trees the JDK makes of 207 small documents in `tests/fixtures/xml/trees.jdk.txt`:

- Whitespace is kept: text between elements is a text node, whatever `xml:space` says.
- Adjacent text is one node: `a&amp;b`, `&#x41;` and an internal entity merge into the text around them.
- The ends of lines are line feeds, in text and attributes alike (CR LF and CR become LF).
- An attribute value has its tabs, line feeds and carriage returns as spaces; a character reference
  to one keeps it. An attribute the DTD declares as a token type (`NMTOKENS`, an enumeration) has
  its spaces collapsed and trimmed.
- The DTD's defaults of attributes are attributes of the element, after those written.
- Comments and processing instructions before and after the root element are children of the
  document node; the XML declaration and the whitespace beside the root are no nodes.
- With `Namespaces` a name that starts with its only colon has no prefix, and the target of a processing instruction
  may have a colon.
- Attributes are in source order. The JDK keeps them sorted by name, a difference only its
  `attributes` map shows, which the Kotlin frontend refuses.

These fail the parse, as they do in the JDK: an empty text, mismatched tags, an undeclared entity in a
document without an external DTD, an attribute written twice, character references to U+0000, U+FFFF
or a surrogate, a raw control character, a byte order mark inside the text (a decoder removes one, a
`String` keeps it), whitespace before the XML declaration, text after the root element, two roots,
a version that is not `1.0` (`1.0?`, `1.00`), and with `Namespaces` an unbound prefix, the prefix `xmlns` of an
element, a prefix bound to no namespace, one attribute written by two prefixes, and a declaration that gives `xml`
another namespace, or the namespace of `xml` or `xmlns` to anything else.

### Known differences from the JDK

| Case | JDK | here |
| --- | --- | --- |
| XML 1.1 (`<?xml version="1.1"?>`) | parsed | the parse fails |
| an undeclared entity in a document with an external DTD read as empty | dropped | the parse fails |
| a name the DTD gives a default attribute that is none of Namespaces in XML (`a::b`, `a:1`), with `Namespaces` | parsed | the parse fails |
| an external DTD or entity without the resolver that reads it as empty | fetched; the exception of the fetch where that fails | never fetched: the parse fails |
| entities that expand into a great deal | the parse fails past 64,000 expansions (JDK 21) or 2,500 (JDK 27), a limit its properties move | the parse fails past `System.Xml`'s 10,000,000 characters read from entities |
| the position of an error | `lineNumber`, `columnNumber` | not kept; the Kotlin frontend refuses both by name |
| the text of an error | the parser's message, in the JVM's locale | a fixed message; the Kotlin frontend refuses `message` by name |
| a malformed text without an error handler (`setErrorHandler(null)` included) | a line `[Fatal Error] :line:column: message` on standard error before the exception | the exception alone |
| bytes that declare an encoding the JDK has but not every JDK must (`windows-1252`, …) | decoded by it, or a parse error in bytes of UTF-16 | refused: `XmlRefusedEncoding` names it |

## Kotlin

The Kotlin frontend lowers `org.w3c.dom` and `javax.xml.parsers` onto the operations
([Kotlin frontend](../architecture/KOTLIN-FRONTEND.md)):

- `DocumentBuilderFactory.newInstance()`, `newDefaultInstance()`, `newNSInstance()`,
  `setNamespaceAware`, `isNamespaceAware` (read, assigned, and in `apply { isNamespaceAware = … }`,
  the one `apply` the subset has), `setFeature(XMLConstants.FEATURE_SECURE_PROCESSING, b)` (it
  changes nothing here), `setFeature("http://apache.org/xml/features/disallow-doctype-decl", b)` (the
  option `DoctypeRefused`), the setters left at their defaults (`setValidating(false)` and the like),
  `newDocumentBuilder()`.
- `DocumentBuilder.setEntityResolver { _, _ -> InputSource(StringReader("")) }` (the option
  `ExternalEntitiesEmpty`), `setEntityResolver(null)`, `setErrorHandler(null)`,
  `parse(InputSource(StringReader(text)))`, whose declaration of an encoding is ignored, and
  `parse(text.byteInputStream())` with no charset or one of the six of `Charsets` or
  `StandardCharsets` (`XmlParseEncoded`). Both throw the module's `SAXParseException`, a
  `SAXException`, on a malformed text; the bytes throw an `IOException` whose message is the
  encoding they declare where it is none of the six, the JDK's `UnsupportedEncodingException` for a
  name it does not know and a deviation for one it knows.
- Every node type is `xml.node`: `nodeType` (a `Short`, compared with `Node.ELEMENT_NODE` and the
  other constants), `nodeName`, `tagName`, `nodeValue`, `textContent` (null for the document and its
  type, the text below an element with comments and processing instructions left out), `data`,
  `target`, `childNodes`, `parentNode`, `ownerDocument`, `documentElement`, `doctype`, `firstChild`,
  `lastChild`, `nextSibling`, `previousSibling`, `hasChildNodes()`, `hasAttributes()`,
  `getAttribute` (empty when absent), `hasAttribute`, `getElementsByTagName` (pre-order, `*` for
  every element), `normalize()` (a parsed document is normal already), `isSameNode`, and the getter
  forms `getNodeName()` and so on.
- `NodeList` is a class of the module over a list of nodes: `length` and `item(i)`, null outside the
  list. No document changes, so a list seen once is what a live list would show. `==` and `===` are the
  identity of the JDK's lists, also inside a data class, a pair or a list: the `childNodes` of one node
  are one object, those of any two texts, CDATA sections, comments or processing instructions one
  empty list, and every `getElementsByTagName` gives a new one. A `NodeList` as a key is refused.
- `is`, `!is`, `as`, `as?` and `as T?` of a node type compare the kind: `Text` is a text or a CDATA
  section, `CharacterData` also a comment; a failed `as` throws `ClassCastException`.
- Refused by name: every change to a document (`appendChild`, `setAttribute`, `createElement`, …),
  `attributes` and the attributes as nodes, the names of namespaces (`localName`, `namespaceURI`,
  `prefix`, the `…NS` functions), `parse` of a file, a stream or a URI, the bytes of any other charset,
  any other entity resolver and any other feature, and the position and message of a `SAXException`.

## C#

`CSharpXml.Tree` is a class the generated class nests, `XmlTree` with its `Node`, over `System.Xml`
set up to read as the JDK does: an `XmlTextReader` without `Namespaces`, since with them it refuses a colon in the
target of a processing instruction and lets any prefix have the namespace of `xml` (the tree checks its prefixes itself
where the option asks for it), `DtdProcessing.Parse`, `WhitespaceHandling.All`, `EntityHandling.ExpandEntities` and
`Normalization`, wrapped by an `XmlReader` that applies the DTD's defaults and types without
validating, loaded into an `XmlDocument` that preserves whitespace and copied into the tree. An
`XmlResolver` reads every external entity as empty or refuses it; `DoctypeRefused` sets
`DtdProcessing.Prohibit`. `ParseEncoded` writes and reads the bytes by the code pages of the six
charsets (65001, 1200, 1201, 28591, 20127) with the rules of [Bytes](#bytes). `DtdProcessing` came with .NET
Framework 4.0, so the first profile with the operations is .NET Framework 4.6; the older profiles
refuse them.

## Go

A document is a `*plyXmlDocument`, a node a `*plyXmlNode`, and every read of the tree a field or an element:
`n.name`, `int32(len(n.children))`, `n.children[i]`, `n.attributes[i].value`; the parent of the document is `nil`. The
parses are `plyParseXml` and `plyParseXmlBytes`, a parser of XML 1.0 and of Namespaces in XML 1.0 in the package's
`polyrt.go`: Go's `encoding/xml` gives a CDATA section as text, reads no declaration of a DTD and lets an attribute be
written twice. Which characters a name may have, its reader is asked. Known differences from the JDK beside those
above:

| Case | JDK | Go |
| --- | --- | --- |
| `<!NOTATION n PUBLIC 'p''u'>`, no space between the two | parsed | the parse fails |
| a carriage return an entity gives, `<!ENTITY e "&#13;">` and `&e;` in the content | a line feed | a carriage return, as the recommendation has it |
| a name that starts with a colon, `<:a/>` with `Namespaces` | parsed | the parse fails |

## Other backends

No other backend has a form of XML yet; each refuses a module that uses it by name (JavaScript every
operation with `PLY1152`, "'XmlParse' cannot be expressed").
