using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <content>
/// The XML of the IR (#4861, <c>docs/reference/xml.md</c>): a parser of XML 1.0 and of its namespaces, written from
/// the two recommendations of the W3C. Go's <c>encoding/xml</c> gives a CDATA section as text, reads no declaration of a
/// DTD and lets an attribute be written twice; what it has are the tables of the characters of names, which its
/// reader is asked for. The tree is the one the JDK's parser makes.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The name of the type of a parsed document.</summary>
  public const string XmlDocument = "plyXmlDocument";

  /// <summary>The name of the type of a node of a document.</summary>
  public const string XmlNode = "plyXmlNode";

  /// <summary>The name of the type of an attribute, and of a prefix with what it is bound to.</summary>
  private const string XmlAttribute = "plyXmlAttribute";

  /// <summary>The name of the type of an entity of the DTD.</summary>
  private const string XmlEntity = "plyXmlEntity";

  /// <summary>The name of the type of an attribute the DTD declares.</summary>
  private const string XmlDeclared = "plyXmlDeclared";

  /// <summary>The name of the type the parser panics with.</summary>
  private const string XmlError = "plyXmlError";

  /// <summary>The name of the helper that parses a text: the text and the options of <see cref="IrXml"/>.</summary>
  public const string ParseXml = "plyParseXml";

  /// <summary>The name of the type of the parser.</summary>
  private const string XmlParser = "plyXmlParser";

  /// <summary>The name of the helper that parses the bytes of a text: the text, the charset and the options of <see cref="IrXml"/>.</summary>
  public const string ParseXmlBytes = "plyParseXmlBytes";

  /// <summary>The name of the pattern of the encoding an XML declaration names.</summary>
  private const string XmlEncoding = "plyXmlEncoding";

  /// <summary>The name of the helper that decodes the bytes of a document.</summary>
  private const string XmlText = "plyXmlText";

  /// <summary>The packages only the helpers of XML import: their names are taken in a module with XML alone.</summary>
  public static IReadOnlyList<(string Name, string Path)> XmlPackages { get; } = [("xml", "encoding/xml")];

  private static readonly string[] _treeOfXml = [XmlDocument, XmlNode, XmlAttribute];

  private static readonly string[] _parserOfXml = [.. _treeOfXml, XmlParser, XmlEntity, XmlDeclared, XmlError];

  /// <summary>The helpers a helper of XML needs beside itself.</summary>
  /// <param name="name">The name of one of the four the writer names.</param>
  /// <returns>Their names.</returns>
  public static IReadOnlyList<string> PartsOfXml(string name) => name switch {
    ParseXml => _parserOfXml,
    ParseXmlBytes => [.. _parserOfXml, ParseXml, XmlText, XmlEncoding],
    _ => _treeOfXml
  };

  /// <summary>Whether a file of the package holds the parser of XML.</summary>
  /// <param name="file">The file.</param>
  /// <returns><see langword="true"/> where it may import <see cref="XmlPackages"/>.</returns>
  public static bool HasXml(GoFile file) => file.Declarations.Any(declaration => declaration is GoTypeDecl { Name: XmlParser });

  /// <summary>The text of a helper of XML, or <see langword="null"/> for another name.</summary>
  private static string? XmlHelperText(string name) => _xml.GetValueOrDefault(name);

  private static readonly Dictionary<string, string> _xml = new() {
    [XmlDocument] = """
      // plyXmlDocument is a parsed document. One that failed has a root without children, and the name of the
      // encoding it declares where that is why.
      type plyXmlDocument struct {
      	root    *plyXmlNode
      	failed  bool
      	refused string
      }
      """,
    [XmlNode] = """
      // plyXmlNode is a node of a document; its kind is the DOM's nodeType.
      type plyXmlNode struct {
      	kind        int32
      	name, value string
      	parent      *plyXmlNode
      	children    []*plyXmlNode
      	attributes  []plyXmlAttribute
      }
      """,
    [XmlAttribute] = """
      type plyXmlAttribute struct {
      	name, value string
      }
      """,
    [XmlEntity] = """
      // plyXmlEntity is a declared entity. One outside of the document has no text.
      type plyXmlEntity struct {
      	text               string
      	external, unparsed bool
      }
      """,
    [XmlDeclared] = """
      // plyXmlDeclared is a declared attribute: whether spaces in it are collapsed, and its default.
      type plyXmlDeclared struct {
      	name, value        string
      	tokens, hasDefault bool
      }
      """,
    [XmlError] = """
      // plyXmlError is what the parser panics with for a text that is no well-formed document.
      type plyXmlError struct{}
      """,
    [ParseXml] = """
      // plyParseXml parses a text. The options are 1 to bind the prefixes of names, 2 to read entities outside
      // of the document as empty, 4 to refuse a document type declaration.
      func plyParseXml(text string, options int32) (document *plyXmlDocument) {
      	document = &plyXmlDocument{root: &plyXmlNode{kind: 9, name: "#document"}}
      	defer func() {
      		if r := recover(); r != nil {
      			if _, ok := r.(plyXmlError); !ok {
      				panic(r)
      			}
      			document = &plyXmlDocument{root: &plyXmlNode{kind: 9, name: "#document"}, failed: true}
      		}
      	}()
      	p := &plyXmlParser{options: options, entities: map[string]*plyXmlEntity{}, parameters: map[string]*plyXmlEntity{}, declared: map[string][]plyXmlDeclared{}}
      	p.text = strings.ReplaceAll(strings.ReplaceAll(text, "\r\n", "\n"), "\r", "\n")
      	p.document(document.root)
      	return document
      }
      """,
    [XmlParser] = """
      // plyXmlParser reads XML 1.0. It reads text from the position at on, and for an entity its text in between.
      type plyXmlParser struct {
      	text                 string
      	at                   int
      	options              int32
      	entities, parameters map[string]*plyXmlEntity
      	declared             map[string][]plyXmlDeclared
      	// The entities being read, the characters read from entities, and the text in front of the next node.
      	open     []string
      	expanded int
      	run      []byte
      	// The prefixes bound here, each with its name of a namespace.
      	bound []plyXmlAttribute
      }

      func (p *plyXmlParser) fail() {
      	panic(plyXmlError{})
      }

      func (p *plyXmlParser) check(holds bool) {
      	if !holds {
      		p.fail()
      	}
      }

      // skip goes behind what where it comes next.
      func (p *plyXmlParser) skip(what string) bool {
      	if !strings.HasPrefix(p.text[p.at:], what) {
      		return false
      	}
      	p.at += len(what)
      	return true
      }

      func (p *plyXmlParser) expect(what string) {
      	p.check(p.skip(what))
      }

      // until gives the text up to end and goes behind it.
      func (p *plyXmlParser) until(end string) string {
      	n := strings.Index(p.text[p.at:], end)
      	p.check(n >= 0)
      	from := p.at
      	p.at += n + len(end)
      	return p.text[from : from+n]
      }

      func (p *plyXmlParser) space() bool {
      	from := p.at
      	for p.at < len(p.text) && strings.IndexByte(" \t\n", p.text[p.at]) >= 0 {
      		p.at++
      	}
      	return p.at > from
      }

      func (p *plyXmlParser) spaced() {
      	p.check(p.space())
      }

      // token gives the characters of names that come next. The tables of encoding/xml tell those outside ASCII.
      func (p *plyXmlParser) token() string {
      	from, ascii := p.at, true
      	for ; p.at < len(p.text); p.at++ {
      		c := p.text[p.at]
      		if c >= utf8.RuneSelf {
      			ascii = false
      		} else if !(c >= 0x61 && c <= 0x7A || c >= 0x3F && c <= 0x5A && c > 0x40 || c >= 0x30 && c <= 0x3A || c == 0x5F || c == 0x2D || c == 0x2E) {
      			break
      		}
      	}
      	token := p.text[from:p.at]
      	p.check(token != "")
      	if !ascii {
      		_, err := xml.NewDecoder(strings.NewReader("<_" + strings.ReplaceAll(token, ":", "_") + "/>")).RawToken()
      		p.check(err == nil)
      	}
      	return token
      }

      // name gives the name that comes next, of an element or attribute one that a prefix may stand in front of.
      func (p *plyXmlParser) name(prefixed bool) string {
      	name := p.token()
      	parts := []string{name}
      	if prefixed && p.options&1 != 0 {
      		parts = strings.Split(name, ":")
      		p.check(len(parts) <= 2)
      	}
      	for _, part := range parts {
      		p.check(part != "" && (part[0] > 0x39 || part[0] < 0x2D))
      		if part[0] >= utf8.RuneSelf {
      			_, err := xml.NewDecoder(strings.NewReader("<" + strings.ReplaceAll(part, ":", "_") + "/>")).RawToken()
      			p.check(err == nil)
      		}
      	}
      	return name
      }

      func (p *plyXmlParser) quote() string {
      	if p.skip("'") {
      		return "'"
      	}
      	p.expect("\"")
      	return "\""
      }

      // add makes a node behind the text in front of it.
      func (p *plyXmlParser) add(parent *plyXmlNode, kind int32, name, value string) *plyXmlNode {
      	p.flush(parent)
      	node := &plyXmlNode{kind: kind, name: name, value: value, parent: parent}
      	parent.children = append(parent.children, node)
      	return node
      }

      func (p *plyXmlParser) flush(parent *plyXmlNode) {
      	if len(p.run) > 0 {
      		parent.children = append(parent.children, &plyXmlNode{kind: 3, name: "#text", value: string(p.run), parent: parent})
      		p.run = p.run[:0]
      	}
      }

      func (p *plyXmlParser) document(root *plyXmlNode) {
      	for _, r := range p.text {
      		p.check(r >= 0x20 && r < 0xFFFE || r > 0xFFFF || r == 0x09 || r == 0x0A)
      	}
      	if strings.HasPrefix(p.text, "<?xml") && len(p.text) > 5 && strings.IndexByte(" \t\n", p.text[5]) >= 0 {
      		p.at = 5
      		p.declaration()
      	}
      	hasDoctype, hasElement := false, false
      	for p.space(); p.at < len(p.text); p.space() {
      		if p.other(root) {
      			continue
      		}
      		p.check(!hasElement)
      		if p.skip("<!DOCTYPE") {
      			p.check(!hasDoctype && p.options&4 == 0)
      			hasDoctype = true
      			p.doctype(root)
      			continue
      		}
      		p.expect("<")
      		p.element(root)
      		hasElement = true
      	}
      	p.check(hasElement)
      }

      // declaration reads the XML declaration behind its name.
      func (p *plyXmlParser) declaration() {
      	p.spaced()
      	p.expect("version")
      	p.check(p.literal() == "1.0")
      	spaced := p.space()
      	if spaced && p.skip("encoding") {
      		p.literal()
      		spaced = p.space()
      	}
      	if spaced && p.skip("standalone") {
      		value := p.literal()
      		p.check(value == "yes" || value == "no")
      		p.space()
      	}
      	p.expect("?>")
      }

      // literal reads the value of a part of the XML declaration.
      func (p *plyXmlParser) literal() string {
      	p.space()
      	p.expect("=")
      	p.space()
      	return p.until(p.quote())
      }

      // other reads a comment or a processing instruction.
      func (p *plyXmlParser) other(parent *plyXmlNode) bool {
      	if p.skip("<!--") {
      		text := p.until("--")
      		p.expect(">")
      		if parent != nil {
      			p.add(parent, 8, "#comment", text)
      		}
      		return true
      	}
      	if !p.skip("<?") {
      		return false
      	}
      	name := p.name(false)
      	p.check(strings.ToLower(name) != "xml")
      	if !p.skip("?>") {
      		p.spaced()
      		text := p.until("?>")
      		if parent != nil {
      			p.add(parent, 7, name, text)
      		}
      	} else if parent != nil {
      		p.add(parent, 7, name, "")
      	}
      	return true
      }

      // element reads an element behind its "<".
      func (p *plyXmlParser) element(parent *plyXmlNode) {
      	node := p.add(parent, 1, p.name(true), "")
      	outer := len(p.bound)
      	for p.space() && !strings.HasPrefix(p.text[p.at:], ">") && !strings.HasPrefix(p.text[p.at:], "/>") {
      		name := p.name(true)
      		for _, other := range node.attributes {
      			p.check(other.name != name)
      		}
      		p.space()
      		p.expect("=")
      		p.space()
      		value := p.value()
      		for _, declared := range p.declared[node.name] {
      			if declared.name == name && declared.tokens {
      				value = strings.Join(strings.FieldsFunc(value, func(r rune) bool { return r == 0x20 }), " ")
      			}
      		}
      		node.attributes = append(node.attributes, plyXmlAttribute{name, value})
      	}
      	written := len(node.attributes)
      defaults:
      	for _, declared := range p.declared[node.name] {
      		if !declared.hasDefault {
      			continue
      		}
      		for _, other := range node.attributes[:written] {
      			if other.name == declared.name {
      				continue defaults
      			}
      		}
      		node.attributes = append(node.attributes, plyXmlAttribute{declared.name, declared.value})
      	}
      	if p.options&1 != 0 {
      		p.bind(node)
      	}
      	if !p.skip("/>") {
      		p.expect(">")
      		p.content(node)
      		p.flush(node)
      		p.expect("</")
      		p.check(p.token() == node.name)
      		p.space()
      		p.expect(">")
      	}
      	p.bound = p.bound[:outer]
      }

      // bind binds the prefixes an element declares and asks for those it has.
      func (p *plyXmlParser) bind(node *plyXmlNode) {
      	xmlSpace, xmlnsSpace := "http://www.w3.org/XML/1998/namespace", "http://www.w3.org/2000/xmlns/"
      	for _, attribute := range node.attributes {
      		prefix := strings.TrimPrefix(attribute.name, "xmlns:")
      		if attribute.name == "xmlns" {
      			p.check(attribute.value != xmlSpace && attribute.value != xmlnsSpace)
      		} else if prefix != attribute.name {
      			p.check(prefix != "xmlns" && attribute.value != "" && attribute.value != xmlnsSpace && (prefix == "xml") == (attribute.value == xmlSpace))
      			p.bound = append(p.bound, plyXmlAttribute{prefix, attribute.value})
      		}
      	}
      	space := func(name string) string {
      		prefix, _, found := strings.Cut(name, ":")
      		if !found {
      			return ""
      		}
      		if prefix == "xml" {
      			return xmlSpace
      		}
      		for i := len(p.bound) - 1; i >= 0; i-- {
      			if p.bound[i].name == prefix {
      				return p.bound[i].value
      			}
      		}
      		p.fail()
      		return ""
      	}
      	space(node.name)
      	seen := map[plyXmlAttribute]bool{}
      	for _, attribute := range node.attributes {
      		if strings.HasPrefix(attribute.name, "xmlns:") || !strings.Contains(attribute.name, ":") {
      			continue
      		}
      		key := plyXmlAttribute{attribute.name[strings.Index(attribute.name, ":")+1:], space(attribute.name)}
      		p.check(!seen[key])
      		seen[key] = true
      	}
      }

      // content reads what is inside of an element or an entity, up to an end tag or the end of the text.
      func (p *plyXmlParser) content(parent *plyXmlNode) {
      	for p.at < len(p.text) && !strings.HasPrefix(p.text[p.at:], "</") {
      		if p.other(parent) {
      			continue
      		}
      		if p.skip("<![CDATA[") {
      			p.add(parent, 4, "#cdata-section", p.until("]]>"))
      			continue
      		}
      		if p.skip("<") {
      			p.element(parent)
      			continue
      		}
      		if p.skip("&") {
      			p.reference(parent)
      			continue
      		}
      		n := strings.IndexAny(p.text[p.at:], "<&")
      		if n < 0 {
      			n = len(p.text) - p.at
      		}
      		text := p.text[p.at : p.at+n]
      		p.check(!strings.Contains(text, "]]>"))
      		p.run = append(p.run, text...)
      		p.at += n
      	}
      }

      // reference reads a reference in the content of an element behind its "&".
      func (p *plyXmlParser) reference(parent *plyXmlNode) {
      	if p.skip("#") {
      		p.run = utf8.AppendRune(p.run, p.character())
      		return
      	}
      	name := p.name(false)
      	p.expect(";")
      	if text := p.predefined(name); text != "" {
      		p.run = append(p.run, text...)
      		return
      	}
      	entity := p.entities[name]
      	p.check(entity != nil && !entity.unparsed && (!entity.external || p.options&2 != 0))
      	p.inside(name, entity, func() { p.content(parent) })
      }

      // inside reads the text of an entity, all of it.
      func (p *plyXmlParser) inside(name string, entity *plyXmlEntity, read func()) {
      	for _, other := range p.open {
      		p.check(other != name)
      	}
      	p.expanded += utf8.RuneCountInString(entity.text)
      	p.check(p.expanded <= 10000000)
      	text, at := p.text, p.at
      	p.open = append(p.open, name)
      	p.text, p.at = entity.text, 0
      	read()
      	p.check(p.at == len(p.text))
      	p.text, p.at = text, at
      	p.open = p.open[:len(p.open)-1]
      }

      func (p *plyXmlParser) predefined(name string) string {
      	switch name {
      	case "lt":
      		return "<"
      	case "gt":
      		return ">"
      	case "amp":
      		return "&"
      	case "apos":
      		return "'"
      	case "quot":
      		return "\""
      	}
      	return ""
      }

      // character reads a reference to a character behind its "&#".
      func (p *plyXmlParser) character() rune {
      	base := rune(10)
      	if p.skip("x") {
      		base = 16
      	}
      	digits := p.until(";")
      	p.check(digits != "")
      	var r rune
      	for _, digit := range digits {
      		at := strings.IndexRune("0123456789ABCDEFabcdef", digit)
      		if at > 15 {
      			at -= 6
      		}
      		p.check(at >= 0 && rune(at) < base)
      		r = r*base + rune(at)
      		p.check(r <= utf8.MaxRune)
      	}
      	p.check(r >= 0x20 && r < 0xD800 || r > 0xDFFF && r < 0xFFFE || r > 0xFFFF || r == 0x09 || r == 0x0A || r == 0x0D)
      	return r
      }

      // value reads the value of an attribute between its quotes.
      func (p *plyXmlParser) value() string {
      	raw := p.until(p.quote())
      	if !strings.ContainsAny(raw, "<&\t\n") {
      		return raw
      	}
      	var value []byte
      	p.expand(raw, &value)
      	return string(value)
      }

      func (p *plyXmlParser) expand(raw string, value *[]byte) {
      	text, at := p.text, p.at
      	p.text, p.at = raw, 0
      	for p.at < len(p.text) {
      		c := p.text[p.at]
      		p.at++
      		if c == 0x3C {
      			p.fail()
      		} else if c == 0x09 || c == 0x0A || c == 0x0D {
      			*value = append(*value, " "...)
      		} else if c != 0x26 {
      			*value = append(*value, c)
      		} else if p.skip("#") {
      			*value = utf8.AppendRune(*value, p.character())
      		} else {
      			name := p.name(false)
      			p.expect(";")
      			if known := p.predefined(name); known != "" {
      				*value = append(*value, known...)
      				continue
      			}
      			entity := p.entities[name]
      			p.check(entity != nil && !entity.external)
      			p.inside(name, entity, func() {
      				p.expand(p.text, value)
      				p.at = len(p.text)
      			})
      		}
      	}
      	p.text, p.at = text, at
      }

      // outside reads the name of an entity outside of the document: a public one, where it has any, and a system
      // one, which a notation may lack.
      func (p *plyXmlParser) outside(notation bool) bool {
      	if p.skip("SYSTEM") {
      		p.spaced()
      		p.until(p.quote())
      		return true
      	}
      	if !p.skip("PUBLIC") {
      		return false
      	}
      	p.spaced()
      	for _, r := range p.until(p.quote()) {
      		p.check(r == 0x0A || r == 0x20 || r >= 0x61 && r <= 0x7A || r >= 0x41 && r <= 0x5A || r >= 0x30 && r <= 0x39 || strings.ContainsRune("-'()+,./:=?;!*#@$_%", r))
      	}
      	if spaced := p.space(); !notation || strings.HasPrefix(p.text[p.at:], "'") || strings.HasPrefix(p.text[p.at:], "\"") {
      		p.check(spaced)
      		p.until(p.quote())
      	}
      	return true
      }

      func (p *plyXmlParser) doctype(root *plyXmlNode) {
      	p.spaced()
      	p.add(root, 10, p.name(true), "")
      	external := false
      	if p.space() {
      		external = p.outside(false)
      		p.space()
      	}
      	if p.skip("[") {
      		p.subset()
      		p.expect("]")
      		p.space()
      	}
      	p.expect(">")
      	p.check(!external || p.options&2 != 0)
      }

      // subset reads the declarations inside of the document, or those of an entity.
      func (p *plyXmlParser) subset() {
      	for p.space(); p.at < len(p.text) && p.text[p.at] != 0x5D; p.space() {
      		if p.skip("%") {
      			name := p.name(false)
      			p.expect(";")
      			if entity := p.parameters[name]; entity != nil {
      				p.check(!entity.external || p.options&2 != 0)
      				p.inside("%"+name, entity, p.subset)
      			}
      			continue
      		}
      		if p.other(nil) {
      			continue
      		}
      		if p.skip("<!ENTITY") {
      			p.entity()
      		} else if p.skip("<!ATTLIST") {
      			p.attributes()
      		} else if p.skip("<!ELEMENT") {
      			p.spaced()
      			p.name(false)
      			p.spaced()
      			if !p.skip("EMPTY") && !p.skip("ANY") {
      				p.model(true)
      			}
      		} else {
      			p.expect("<!NOTATION")
      			p.spaced()
      			p.name(false)
      			p.spaced()
      			p.check(p.outside(true))
      		}
      		p.space()
      		p.expect(">")
      	}
      }

      func (p *plyXmlParser) entity() {
      	p.spaced()
      	entities, parameter := p.entities, p.skip("%")
      	if parameter {
      		p.spaced()
      		entities = p.parameters
      	}
      	name := p.name(false)
      	p.spaced()
      	entity := &plyXmlEntity{}
      	if p.outside(false) {
      		entity.external = true
      		if p.space() && !parameter && p.skip("NDATA") {
      			p.spaced()
      			p.name(false)
      			entity.unparsed = true
      		}
      	} else {
      		entity.text = p.replacement(p.until(p.quote()))
      	}
      	if entities[name] == nil {
      		entities[name] = entity
      	}
      }

      // replacement gives the text of an entity as it is read where it is used: references to characters replaced.
      func (p *plyXmlParser) replacement(raw string) string {
      	p.check(!strings.Contains(raw, "%"))
      	text, at := p.text, p.at
      	p.text, p.at = raw, 0
      	var value []byte
      	for p.at < len(p.text) {
      		from := p.at
      		if !p.skip("&") {
      			p.at++
      		} else if p.skip("#") {
      			value = utf8.AppendRune(value, p.character())
      			continue
      		} else {
      			p.name(false)
      			p.expect(";")
      		}
      		value = append(value, p.text[from:p.at]...)
      	}
      	p.text, p.at = text, at
      	return string(value)
      }

      // model reads what an element may contain, which a parser that does not validate has no use for.
      func (p *plyXmlParser) model(outer bool) {
      	p.expect("(")
      	p.space()
      	if outer && p.skip("#PCDATA") {
      		p.space()
      		names := false
      		for p.skip("|") {
      			p.space()
      			p.name(false)
      			p.space()
      			names = true
      		}
      		p.expect(")")
      		p.check(p.skip("*") || !names)
      		return
      	}
      	separator := ""
      	for {
      		if strings.HasPrefix(p.text[p.at:], "(") {
      			p.model(false)
      		} else {
      			p.name(false)
      			p.often()
      		}
      		p.space()
      		if p.skip(")") {
      			break
      		}
      		if separator == "" {
      			separator = "|"
      			if strings.HasPrefix(p.text[p.at:], ",") {
      				separator = ","
      			}
      		}
      		p.expect(separator)
      		p.space()
      	}
      	p.often()
      }

      func (p *plyXmlParser) often() {
      	if !p.skip("?") && !p.skip("*") {
      		p.skip("+")
      	}
      }

      // attributes reads the declarations of the attributes of an element; the first of an attribute holds.
      func (p *plyXmlParser) attributes() {
      	p.spaced()
      	element := p.name(false)
      declarations:
      	for p.space() && !strings.HasPrefix(p.text[p.at:], ">") {
      		attribute := plyXmlDeclared{name: p.name(false), tokens: true}
      		p.spaced()
      		if strings.HasPrefix(p.text[p.at:], "(") {
      			p.choice(false)
      		} else {
      			kind := p.token()
      			attribute.tokens = kind != "CDATA"
      			switch kind {
      			case "CDATA", "ID", "IDREF", "IDREFS", "ENTITY", "ENTITIES", "NMTOKEN", "NMTOKENS":
      			case "NOTATION":
      				p.spaced()
      				p.choice(true)
      			default:
      				p.fail()
      			}
      		}
      		p.spaced()
      		if !p.skip("#REQUIRED") && !p.skip("#IMPLIED") {
      			if p.skip("#FIXED") {
      				p.spaced()
      			}
      			attribute.value, attribute.hasDefault = p.value(), true
      			if attribute.tokens {
      				attribute.value = strings.Join(strings.FieldsFunc(attribute.value, func(r rune) bool { return r == 0x20 }), " ")
      			}
      		}
      		for _, other := range p.declared[element] {
      			if other.name == attribute.name {
      				continue declarations
      			}
      		}
      		p.declared[element] = append(p.declared[element], attribute)
      	}
      }

      // choice reads the values an attribute may have, the names of notations or any tokens.
      func (p *plyXmlParser) choice(names bool) {
      	p.expect("(")
      	for {
      		p.space()
      		if names {
      			p.name(false)
      		} else {
      			p.token()
      		}
      		p.space()
      		if !p.skip("|") {
      			break
      		}
      	}
      	p.expect(")")
      }
      """,
    [ParseXmlBytes] = """
      // plyParseXmlBytes parses the bytes of a text in a charset: 1 UTF-8, 2 UTF-16 behind a mark, 3 and 4 UTF-16
      // in big- and little-endian order, 5 ISO-8859-1, 6 US-ASCII.
      func plyParseXmlBytes(text string, charset, options int32) *plyXmlDocument {
      	if charset < 1 || charset > 6 {
      		panic("argument out of range")
      	}
      	failed := &plyXmlDocument{root: &plyXmlNode{kind: 9, name: "#document"}, failed: true}
      	data := []byte(text)
      	if charset >= 5 {
      		data = data[:0]
      		for _, r := range text {
      			if r > 0xFF || r > 0x7F && charset == 6 {
      				r = 0x3F
      			}
      			data = append(data, byte(r))
      		}
      	} else if charset >= 2 {
      		units := utf16.Encode([]rune(text))
      		if charset == 2 {
      			units = append([]uint16{0xFEFF}, units...)
      		}
      		data = make([]byte, 0, 2*len(units))
      		for _, unit := range units {
      			if charset == 4 {
      				unit = unit<<8 | unit>>8
      			}
      			data = append(data, byte(unit>>8), byte(unit))
      		}
      	}
      	text, refused, ok := plyXmlText(string(data))
      	if !ok {
      		failed.refused = refused
      		return failed
      	}
      	return plyParseXml(text, options)
      }
      """,
    [XmlEncoding] = """
      var plyXmlEncoding = regexp.MustCompile("^<\\?xml\\s[^>]*?encoding\\s*=\\s*(?:\"([^\"']*)\"|'([^\"']*)')")
      """,
    [XmlText] = """
      // plyXmlText gives the text of the bytes of a document, in the encoding their first bytes and their
      // declaration name, or the name of an encoding that is none of the six.
      func plyXmlText(data string) (text, refused string, ok bool) {
      	latin := func(data string) string {
      		runes := make([]rune, len(data))
      		for i := range runes {
      			runes[i] = rune(data[i])
      		}
      		return string(runes)
      	}
      	// The place of the high byte in a unit of UTF-16, and the name of its order; none for one byte a unit.
      	high, order := 0, ""
      	first := make([]byte, 4)
      	copy(first, data)
      	switch {
      	case strings.HasPrefix(data, "\uFEFF"):
      		data = data[3:]
      	case first[0] == 0xFE && first[1] == 0xFF:
      		data, order = data[2:], "UTF-16BE"
      	case first[0] == 0xFF && first[1] == 0xFE:
      		data, high, order = data[2:], 1, "UTF-16LE"
      	case strings.HasPrefix(data, "\x00<\x00?"):
      		order = "UTF-16BE"
      	case strings.HasPrefix(data, "<\x00?\x00"):
      		high, order = 1, "UTF-16LE"
      	}
      	if order != "" {
      		units := make([]uint16, len(data)/2)
      		unknown := 0
      		for i := range units {
      			units[i] = uint16(data[2*i+high])<<8 | uint16(data[2*i+1-high])
      			if units[i] == 0xFFFD {
      				unknown++
      			}
      		}
      		text = string(utf16.Decode(units))
      		// Half of a surrogate pair is U+FFFD there, and no text.
      		ok = len(data)%2 == 0 && strings.Count(text, "\uFFFD") == unknown
      	} else {
      		head := data
      		if len(head) > 400 {
      			head = head[:400]
      		}
      		text = latin(head)
      	}
      	name := ""
      	if found := plyXmlEncoding.FindStringSubmatch(text); found != nil {
      		name = found[1] + found[2]
      		switch strings.ToUpper(name) {
      		case "UTF-8", "UTF8":
      			name = "UTF-8"
      		case "ISO-8859-1", "LATIN1":
      			name = "ISO-8859-1"
      		case "US-ASCII", "ASCII":
      			name = "US-ASCII"
      		case "UTF-16", "UTF-16BE", "UTF-16LE":
      			name = strings.ToUpper(name)
      		default:
      			return "", name, false
      		}
      	}
      	if order != "" {
      		return text, "", ok && (name == "" || name == "UTF-16" || name == order)
      	}
      	switch name {
      	case "ISO-8859-1":
      		return latin(data), "", true
      	case "US-ASCII":
      		return data, "", strings.IndexFunc(data, func(r rune) bool { return r >= utf8.RuneSelf }) < 0
      	case "UTF-16", "UTF-16BE", "UTF-16LE":
      		return "", "", false
      	}
      	return data, "", utf8.ValidString(data)
      }
      """
  };

}
