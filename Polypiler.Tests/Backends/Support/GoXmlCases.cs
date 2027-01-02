using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Functions that write the whole tree of an XML document as text (#4861), and the documents of
/// <c>tests/fixtures/xml/trees.jdk.txt</c> with the trees the JDK's parser makes of them.
/// </summary>
internal static partial class GoXmlCases {

  private static readonly IrLocal _text = new("text", IrType.String), _options = new("options", IrType.I32), _charset = new("charset", IrType.I32), _index = new("i", IrType.I32);

  /// <summary>
  /// The module: <c>Tree(text, options)</c> and <c>TreeOfBytes(text, charset, options)</c>, which give
  /// <c>failed</c>, with the refused encoding behind it, for a document that failed; what stands at an index of the
  /// root element; the parents of the document and of a node; and whether two reads give one node.
  /// </summary>
  public static IrModule Module { get; } = Make();

  /// <summary>A line of the recording: the options, the document and its tree.</summary>
  [GeneratedRegex("^([0-7]) (.*) => (.*)$")]
  private static partial Regex Line();

  /// <summary>The recorded documents, each as a call of <c>Tree</c> with the tree of the JDK.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Tree)> Recorded { get; } = [
    .. File.ReadAllLines(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "xml", "trees.jdk.txt")).Select(line => Line().Match(line)).Where(match => match.Success)
      .Select(match => (new PrototypeCall("Tree", [Unescaped(match.Groups[2].Value), int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)]), Unescaped(match.Groups[3].Value)))
  ];

  /// <summary>A text in each charset under each declaration, with a mark and without one.</summary>
  public static IReadOnlyList<PrototypeCall> Encoded { get; } = [
    .. from charset in Enumerable.Range(IrXml.Utf8, 6)
       from declaration in new[] { "", "UTF-8", "utf8", "UTF-16", "UTF-16BE", "utf-16le", "ISO-8859-1", "latin1", "US-ASCII", "ASCII", "windows-1252" }
       from mark in new[] { "", "\uFEFF" }
       from body in new[] { "<m>a</m>", "<m a='\u00e9'>\u20ac\u00e9</m>", "\u00fe\u00ff<m/>", "" }
       select new PrototypeCall("TreeOfBytes", [mark + (declaration.Length == 0 ? "" : $"<?xml version=\"1.0\" encoding=\"{declaration}\"?>") + body, charset, 2])
  ];

  /// <summary>A document whose text is made of entities, each ten times the one in front of it, which is 10 to the power of the levels.</summary>
  /// <param name="levels">How many entities there are.</param>
  /// <returns>The document, whose document type is the first node.</returns>
  public static string Multiplied(int levels)
    => "<!DOCTYPE m [" + string.Concat(Enumerable.Range(0, levels).Select(level => $"<!ENTITY e{level} \"{string.Concat(Enumerable.Repeat(level == 0 ? "x" : $"&e{level - 1};", 10))}\">")) + $"]><m>&e{levels - 1};</m>";

  private static string Unescaped(string text) => Escape().Replace(text, match => ((char)int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());

  [GeneratedRegex(@"\\u([0-9a-f]{4})")]
  private static partial Regex Escape();

  private static IrConst I32(int value) => new(IrType.I32, value);

  private static IrExpr Text(string value) => new IrStrConst(value);

  private static IrExpr Joined(params IrExpr[] parts) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, parts);

  private static IrModule Make() {
    IrLocal node = new("node", IrXml.NodeType), document = new("document", IrXml.DocumentType), written = new("written", IrType.String);
    IrExpr Read(IrIntrinsicOp op, params IrExpr[] more) => IrXml.Of(op, [new IrLocalRef(node), .. more]);
    IrExpr Parse() => IrXml.Of(IrIntrinsicOp.XmlParse, new IrLocalRef(_text), new IrLocalRef(_options));
    IrExpr Root() => IrXml.Of(IrIntrinsicOp.XmlChild, IrXml.Of(IrIntrinsicOp.XmlRoot, IrXml.Of(IrIntrinsicOp.XmlParse, new IrLocalRef(_text), I32(0))), I32(0));
    IrFor Each(IrIntrinsicOp count, IrExpr part) => new(new IrBinary(IrBinaryOp.Less, new IrLocalRef(_index), Read(count)),
      new IrBlock([new IrAssign(written, Joined(new IrLocalRef(written), part))]), new IrBlock([new IrAssign(_index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(_index), I32(1)))]));
    IrFunction Whole(string name, IrLocal[] parameters, IrExpr parsed) => new(name, true, IrType.String, parameters, [document], new IrBlock([
      new IrDeclare(document, parsed),
      new IrIf(IrXml.Of(IrIntrinsicOp.XmlFailed, new IrLocalRef(document)), new IrBlock([new IrReturn(Joined(Text("failed"), IrXml.Of(IrIntrinsicOp.XmlRefusedEncoding, new IrLocalRef(document))))]), null),
      new IrReturn(new IrCall("Describe", IrType.String, [IrXml.Of(IrIntrinsicOp.XmlRoot, new IrLocalRef(document))]))
    ]));
    IrFunction Of(string name, IrLocal[] parameters, IrExpr value) => new(name, true, value.Type, parameters, [], new IrBlock([new IrReturn(value)]));
    var index = new IrLocalRef(_index);
    return new("M", [
      new("Describe", false, IrType.String, [node], [written, _index], new IrBlock([
        new IrDeclare(written, Joined(Text("("), new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [Read(IrIntrinsicOp.XmlKind)]), Text(" "), Read(IrIntrinsicOp.XmlName), Text(" ["), Read(IrIntrinsicOp.XmlValue), Text("]"))),
        new IrDeclare(_index, I32(0)),
        Each(IrIntrinsicOp.XmlAttributeCount, Joined(Text(" "), Read(IrIntrinsicOp.XmlAttributeName, index), Text("=["), Read(IrIntrinsicOp.XmlAttributeValue, index), Text("]"))),
        new IrAssign(_index, I32(0)),
        Each(IrIntrinsicOp.XmlChildCount, new IrCall("Describe", IrType.String, [Read(IrIntrinsicOp.XmlChild, index)])),
        new IrReturn(Joined(new IrLocalRef(written), Text(")")))
      ])),
      Whole("Tree", [_text, _options], Parse()),
      Whole("TreeOfBytes", [_text, _charset, _options], IrXml.Of(IrIntrinsicOp.XmlParseEncoded, new IrLocalRef(_text), new IrLocalRef(_charset), new IrLocalRef(_options))),
      Of("ChildAt", [_text, _index], IrXml.Of(IrIntrinsicOp.XmlName, IrXml.Of(IrIntrinsicOp.XmlChild, Root(), index))),
      Of("AttributeAt", [_text, _index], IrXml.Of(IrIntrinsicOp.XmlAttributeName, Root(), index)),
      Of("ValueAt", [_text, _index], IrXml.Of(IrIntrinsicOp.XmlAttributeValue, Root(), index)),
      Of("LengthOfText", [_text, _options], new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [IrXml.Of(IrIntrinsicOp.XmlValue, IrXml.Of(IrIntrinsicOp.XmlChild, IrXml.Of(IrIntrinsicOp.XmlChild, IrXml.Of(IrIntrinsicOp.XmlRoot, Parse()), I32(1)), I32(0)))])),
      Of("IsOrphan", [_text], new IrIsNone(IrXml.Of(IrIntrinsicOp.XmlParent, new IrUnwrap(IrXml.Of(IrIntrinsicOp.XmlParent, Root()))))),
      Of("IsRoot", [_text], new IrIsNone(IrXml.Of(IrIntrinsicOp.XmlParent, Root()))),
      Of("ParentAt", [_text, _index], IrXml.Of(IrIntrinsicOp.XmlName, new IrUnwrap(IrXml.Of(IrIntrinsicOp.XmlParent, IrXml.Of(IrIntrinsicOp.XmlChild, Root(), index)))))
    ]);
  }

}
