using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Polypiler.Core.IR;

/// <summary>A parsed document of <see cref="IrXml"/> as the interpreter holds it.</summary>
public sealed class XmlTreeDocument {

  internal XmlTreeDocument(bool failed, string refused = "") {
    this.Failed = failed;
    this.Refused = refused;
    this.Root = new XmlTreeNode(this, null, IrXml.DocumentNode, "#document", "");
  }

  /// <summary>Whether the parse failed, which leaves the root without children.</summary>
  public bool Failed { get; }

  /// <summary>The document node.</summary>
  public XmlTreeNode Root { get; }

  /// <summary>The encoding the document declares that the parse of its bytes does not decode; empty for every other document.</summary>
  public string Refused { get; }

}

/// <summary>A node of a <see cref="XmlTreeDocument"/>: made once, so that a node read twice is the same object.</summary>
public sealed class XmlTreeNode {

  internal XmlTreeNode(XmlTreeDocument document, XmlTreeNode? parent, int kind, string name, string value) {
    this.Document = document;
    this.Parent = parent;
    this.Kind = kind;
    this.Name = name;
    this.Value = value;
  }

  /// <summary>The document the node belongs to.</summary>
  public XmlTreeDocument Document { get; }

  /// <summary>The parent; <see langword="null"/> for the document node.</summary>
  public XmlTreeNode? Parent { get; }

  /// <summary>The kind, the DOM's <c>nodeType</c>.</summary>
  public int Kind { get; }

  /// <summary>The name, the DOM's <c>nodeName</c>.</summary>
  public string Name { get; }

  /// <summary>The characters of a text, CDATA section, comment or processing instruction; empty for the other kinds.</summary>
  public string Value { get; internal set; }

  /// <summary>The children, in document order.</summary>
  public List<XmlTreeNode> Children { get; } = [];

  /// <summary>The attributes of an element, names and values in source order, the defaults of the DTD after them.</summary>
  public List<(string Name, string Value)> Attributes { get; } = [];

}

/// <summary>
/// The parse of <see cref="IrIntrinsicOp.XmlParse"/> and the reads of the tree, as the interpreter runs
/// them and as the C# backend's helper writes them: <c>System.Xml</c> set up as the JDK's parser reads a
/// document - the DTD's defaults of attributes applied and its types of attributes normalised, entities
/// expanded into the text around them, whitespace kept, no external entity fetched - and the document
/// copied into a tree in which adjacent text is one node.
/// </summary>
public static class XmlRuntime {

  /// <summary>The text parsed with the options of <see cref="IrXml"/>.</summary>
  /// <param name="text">The text.</param>
  /// <param name="options">The options.</param>
  /// <returns>The document; one that failed where the text is no well-formed document.</returns>
  public static XmlTreeDocument Parse(string text, int options) {
    XmlDocument parsed;
    try {
      parsed = Load(text, options);
    } catch (Exception exception) when (exception is XmlException or ArgumentException) {
      // XmlDocument refuses a version its reader let through, 1.0?, with an ArgumentException.
      return new XmlTreeDocument(failed: true);
    }

    // Both let 1.00 through.
    if (parsed.FirstChild is XmlDeclaration { Version: not "1.0" })
      return new XmlTreeDocument(failed: true);

    var document = new XmlTreeDocument(failed: false);
    Copy(parsed, document.Root);
    return (options & IrXml.Namespaces) == 0 || document.Root.Children.TrueForAll(child => IsBound(child, [])) ? document : new XmlTreeDocument(failed: true);
  }

  /// <summary>The namespaces of the prefixes <c>xml</c> and <c>xmlns</c>, Namespaces in XML 1.0 §3.</summary>
  private const string XmlSpace = "http://www.w3.org/XML/1998/namespace", XmlnsSpace = "http://www.w3.org/2000/xmlns/";

  /// <summary>
  /// Whether the names of a node and of those below it are bound as Namespaces in XML 1.0 asks and the JDK's
  /// parser checks it. <c>System.Xml</c> reads the document without namespaces: with them it refuses a colon in
  /// the target of a processing instruction and takes the namespace of <c>xml</c> for any prefix.
  /// </summary>
  private static bool IsBound(XmlTreeNode node, List<(string Prefix, string Space)> scope) {
    if (node.Kind != IrXml.Element)
      return true;

    var outer = scope.Count;
    foreach (var (name, value) in node.Attributes) {
      if (name == "xmlns" && value is XmlSpace or XmlnsSpace)
        return false;

      if (!name.StartsWith("xmlns:", StringComparison.Ordinal))
        continue;

      var prefix = name["xmlns:".Length..];
      if (!IsLocal(prefix) || prefix == "xmlns" || value is "" or XmlnsSpace || (prefix == "xml") != (value == XmlSpace))
        return false;

      scope.Add((prefix, value));
    }

    if (SpaceOf(node.Name, scope) is null)
      return false;

    var seen = new HashSet<(string Space, string Name)>();
    foreach (var (name, _) in node.Attributes.Where(attribute => attribute.Name.Contains(':') && !attribute.Name.StartsWith("xmlns:", StringComparison.Ordinal))) {
      if (SpaceOf(name, scope) is not { } space || !seen.Add((space, name[(name.IndexOf(':') + 1)..])))
        return false;
    }

    if (!node.Children.TrueForAll(child => IsBound(child, scope)))
      return false;

    scope.RemoveRange(outer, scope.Count - outer);
    return true;
  }

  /// <summary>The namespace of a name's prefix, empty without one; <see langword="null"/> where no namespace is bound to it or the name is none with a prefix.</summary>
  private static string? SpaceOf(string name, List<(string Prefix, string Space)> scope) {
    var colon = name.IndexOf(':');
    // A name that starts with its only colon has no prefix for the JDK's parser.
    if (colon < 0 || colon == 0 && name.LastIndexOf(':') == 0)
      return "";

    if (!IsLocal(name[(colon + 1)..]))
      return null;

    return name[..colon] == "xml" ? XmlSpace : scope.FindLast(bound => bound.Prefix == name[..colon]).Space;
  }

  /// <summary>Whether what stands behind the colon of a name is a name itself, without a colon.</summary>
  private static bool IsLocal(string name) => name.Length > 0 && XmlConvert.IsStartNCNameChar(name[0]) && !name.Contains(':');

  /// <summary>
  /// The text encoded in a charset of <see cref="IrXml"/> and parsed as bytes are (#2746): the encoding found
  /// from a byte order mark or the first bytes, then the one the declaration names, as XML 1.0 Appendix F
  /// and the JDK's parser find it, from the six charsets every JDK has.
  /// </summary>
  /// <param name="text">The text.</param>
  /// <param name="charset">The charset its bytes are made in, <see cref="IrXml.Utf8"/> to <see cref="IrXml.Ascii"/>.</param>
  /// <param name="options">The options.</param>
  /// <returns>The document; one that failed where the bytes are no well-formed document, with <see cref="XmlTreeDocument.Refused"/> where they declare an encoding outside the six.</returns>
  /// <exception cref="IrTrapException">A charset that is none of the six.</exception>
  public static XmlTreeDocument ParseEncoded(string text, int charset, int options) {
    var decoded = Decoded(Encoded(text, charset), out var refused);
    if (refused is not null)
      return new XmlTreeDocument(failed: true, refused);

    return decoded is null ? new XmlTreeDocument(failed: true) : Parse(decoded, options);
  }

  /// <summary>The code pages of the charsets: UTF-8, UTF-16 in big- and in little-endian order, ISO-8859-1 and US-ASCII.</summary>
  private const int Utf8Page = 65001, BigEndianPage = 1201, LittleEndianPage = 1200, Latin1Page = 28591, AsciiPage = 20127;

  /// <summary>What the declaration of UTF-16 names: either order, the one the bytes are in.</summary>
  private const int EitherOrder = -1;

  /// <summary>The bytes of a text in a charset, as the JDK's encoders make them: <c>?</c> for a character the charset lacks, U+FFFD in UTF-16, which writes a big-endian mark first.</summary>
  private static byte[] Encoded(string text, int charset) {
    // The fallback writes its replacement twice for a surrogate pair, which is one character.
    static string Single(string text) => Regex.Replace(text, "[\\uD800-\\uDBFF][\\uDC00-\\uDFFF]", "?");
    static byte[] In(int page, string replacement, string text) => Encoding.GetEncoding(page, new EncoderReplacementFallback(replacement), DecoderFallback.ExceptionFallback).GetBytes(text);
    return charset switch {
      IrXml.Utf8 => In(Utf8Page, "?", text),
      IrXml.Utf16 => [0xFE, 0xFF, .. In(BigEndianPage, "\uFFFD", text)],
      IrXml.Utf16BigEndian => In(BigEndianPage, "\uFFFD", text),
      IrXml.Utf16LittleEndian => In(LittleEndianPage, "\uFFFD", text),
      IrXml.Latin1 => In(Latin1Page, "?", Single(text)),
      IrXml.Ascii => In(AsciiPage, "?", Single(text)),
      _ => throw new IrTrapException(IrTrap.ArgumentOutOfRange)
    };
  }

  /// <summary>The six charsets by the names a declaration gives them, upper case, with the aliases the JDK's parser takes among them.</summary>
  private static readonly Dictionary<string, int> _charsets = new(StringComparer.Ordinal) {
    ["UTF-8"] = Utf8Page, ["UTF8"] = Utf8Page, ["UTF-16"] = EitherOrder, ["UTF-16BE"] = BigEndianPage, ["UTF-16LE"] = LittleEndianPage,
    ["ISO-8859-1"] = Latin1Page, ["LATIN1"] = Latin1Page, ["US-ASCII"] = AsciiPage, ["ASCII"] = AsciiPage
  };

  /// <summary>
  /// The text of bytes as the JDK's parser reads them: <see langword="null"/> where they are no text of the
  /// encoding found, with <paramref name="refused"/> the declared name where it is none of the six.
  /// </summary>
  private static string? Decoded(byte[] bytes, out string? refused) {
    refused = null;
    var (found, start) = bytes switch {
      [0xEF, 0xBB, 0xBF, ..] => (Utf8Page, 3),
      [0xFE, 0xFF, ..] => (BigEndianPage, 2),
      [0xFF, 0xFE, ..] => (LittleEndianPage, 2),
      [0x00, 0x3C, 0x00, 0x3F, ..] => (BigEndianPage, 0),
      [0x3C, 0x00, 0x3F, 0x00, ..] => (LittleEndianPage, 0),
      _ => (Utf8Page, 0)
    };
    var wide = found != Utf8Page;
    var head = Encoding.GetEncoding(wide ? found : Latin1Page, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback)
      .GetString(bytes, start, Math.Min(bytes.Length - start, 400));
    var declared = Regex.Match(head, "^<\\?xml\\s[^>]*?encoding\\s*=\\s*([\"'])([^\"']*)\\1");
    var page = found;
    if (declared.Success) {
      var name = declared.Groups[2].Value;
      if (!_charsets.TryGetValue(name.ToUpperInvariant(), out var named)) {
        refused = name;
        return null;
      }

      // Bytes in UTF-16 declare UTF-16 or their own order; ASCII-compatible ones any charset but UTF-16.
      var wideName = named is EitherOrder or BigEndianPage or LittleEndianPage;
      if (wide ? named != EitherOrder && named != found : wideName)
        return null;

      page = wide ? found : named;
    }

    try {
      return Encoding.GetEncoding(page, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(bytes, start, bytes.Length - start);
    } catch (DecoderFallbackException) {
      return null;
    }
  }

  /// <summary>The text loaded into <c>System.Xml</c>'s document.</summary>
  private static XmlDocument Load(string text, int options) {
    XmlResolver resolver = (options & IrXml.ExternalEntitiesEmpty) != 0 ? new EmptyResolver() : new RefusingResolver();
    var dtd = (options & IrXml.DoctypeRefused) != 0 ? DtdProcessing.Prohibit : DtdProcessing.Parse;
    using var source = new XmlTextReader(new StringReader(text)) {
      Namespaces = false,
      DtdProcessing = dtd,
      XmlResolver = resolver,
      WhitespaceHandling = WhitespaceHandling.All,
      EntityHandling = EntityHandling.ExpandEntities,
      Normalization = true
    };
    var settings = new XmlReaderSettings { DtdProcessing = dtd, ValidationType = ValidationType.DTD, XmlResolver = resolver };
    // The DTD gives the defaults of attributes and the types that normalise them; it does not validate.
    settings.ValidationEventHandler += (_, _) => { };
    using var reader = XmlReader.Create(source, settings);
    var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = resolver };
    document.Load(reader);
    return document;
  }

  /// <summary>The children of a node of <c>System.Xml</c> copied below a node of the tree.</summary>
  private static void Copy(XmlNode from, XmlTreeNode into) {
    foreach (XmlNode child in from.ChildNodes) {
      var kind = KindOf(child);
      // Whitespace beside the root is no node of the document.
      if (kind == 0 || kind == IrXml.Text && into.Kind == IrXml.DocumentNode)
        continue;

      if (kind == IrXml.Text && into.Children.Count > 0 && into.Children[^1].Kind == IrXml.Text) {
        into.Children[^1].Value += child.Value;
        continue;
      }

      var node = new XmlTreeNode(into.Document, into, kind, NameOf(child, kind), child.Value ?? "");
      into.Children.Add(node);
      if (child is XmlElement element) {
        foreach (XmlAttribute attribute in element.Attributes)
          node.Attributes.Add((attribute.Name, attribute.Value));

        Copy(child, node);
      }
    }
  }

  /// <summary>The kind of a node of <c>System.Xml</c>; 0 for the XML declaration, which the DOM has no node of.</summary>
  private static int KindOf(XmlNode node) => node.NodeType switch {
    XmlNodeType.Element => IrXml.Element,
    XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace => IrXml.Text,
    XmlNodeType.CDATA => IrXml.CData,
    XmlNodeType.ProcessingInstruction => IrXml.ProcessingInstruction,
    XmlNodeType.Comment => IrXml.Comment,
    XmlNodeType.DocumentType => IrXml.DocumentTypeNode,
    _ => 0
  };

  /// <summary>The DOM's name of a node of a kind.</summary>
  private static string NameOf(XmlNode node, int kind) => kind switch {
    IrXml.Text => "#text",
    IrXml.CData => "#cdata-section",
    IrXml.Comment => "#comment",
    _ => node.Name
  };

  /// <summary>An operation on XML of its operands, as the interpreter evaluates it.</summary>
  /// <param name="op">An operation of <see cref="IrXml.Operations"/>.</param>
  /// <param name="arguments">The operands: a string, an <see cref="XmlTreeDocument"/>, an <see cref="XmlTreeNode"/> or an integer, as the operation takes them.</param>
  /// <returns>The result; <see langword="null"/> for the parent of the document node.</returns>
  /// <exception cref="IrTrapException">An index outside the children or the attributes.</exception>
  public static object? Evaluate(IrIntrinsicOp op, IReadOnlyList<object?> arguments) => op switch {
    IrIntrinsicOp.XmlParse => Parse((string)arguments[0]!, unchecked((int)(long)arguments[1]!)),
    IrIntrinsicOp.XmlParseEncoded => ParseEncoded((string)arguments[0]!, unchecked((int)(long)arguments[1]!), unchecked((int)(long)arguments[2]!)),
    IrIntrinsicOp.XmlRefusedEncoding => ((XmlTreeDocument)arguments[0]!).Refused,
    IrIntrinsicOp.XmlFailed => ((XmlTreeDocument)arguments[0]!).Failed,
    IrIntrinsicOp.XmlRoot => ((XmlTreeDocument)arguments[0]!).Root,
    IrIntrinsicOp.XmlKind => (long)Node(arguments).Kind,
    IrIntrinsicOp.XmlName => Node(arguments).Name,
    IrIntrinsicOp.XmlValue => Node(arguments).Value,
    IrIntrinsicOp.XmlParent => Node(arguments).Parent,
    IrIntrinsicOp.XmlChildCount => (long)Node(arguments).Children.Count,
    IrIntrinsicOp.XmlChild => At(Node(arguments).Children, arguments[1]),
    IrIntrinsicOp.XmlAttributeCount => (long)Node(arguments).Attributes.Count,
    IrIntrinsicOp.XmlAttributeName => At(Node(arguments).Attributes, arguments[1]).Name,
    IrIntrinsicOp.XmlAttributeValue => At(Node(arguments).Attributes, arguments[1]).Value,
    _ => throw new ArgumentOutOfRangeException(nameof(op), op, "The operation is none on XML.")
  };

  private static XmlTreeNode Node(IReadOnlyList<object?> arguments) => (XmlTreeNode)arguments[0]!;

  private static T At<T>(List<T> items, object? index) {
    var at = (long)index!;
    return at < 0 || at >= items.Count ? throw new IrTrapException(IrTrap.IndexOutOfRange) : items[(int)at];
  }

  /// <summary>Reads every external entity and DTD as an empty text.</summary>
  private sealed class EmptyResolver : XmlResolver {

    public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn) => new MemoryStream();

  }

  /// <summary>Refuses every external entity and DTD, which fails the parse.</summary>
  private sealed class RefusingResolver : XmlResolver {

    public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn) => throw new XmlException("an external entity is not read");

  }

}
