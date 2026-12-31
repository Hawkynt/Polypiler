using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// The XML of the IR (#2746, <c>docs/reference/xml.md</c>): a text parsed into a tree that cannot change,
/// and the reads of the tree. The two types are classes of the library no module declares: a parsed
/// document, <see cref="DocumentType"/>, and a node of one, <see cref="NodeType"/>, which belongs to its
/// document, so that no node of one document is read through another. The operations take their names
/// from the concepts of the DOM - document, node, kind, name, value, parent, children, attributes - and
/// none from the classes of a library; a frontend lowers its library onto them. Each is pure: the parse
/// reads nothing but its text, never a file or the network.
/// </summary>
public static class IrXml {

  static IrXml() {
    Document = Opaque("XmlDocument");
    Node = Opaque("XmlNode");
    DocumentType = IrType.Object(Document);
    NodeType = IrType.Object(Node);
  }

  /// <summary>The class of a parsed document.</summary>
  public static IrClassType Document { get; }

  /// <summary>The class of a node of a parsed document.</summary>
  public static IrClassType Node { get; }

  /// <summary>The type of a reference to a parsed document.</summary>
  public static IrType DocumentType { get; }

  /// <summary>The type of a reference to a node of a parsed document.</summary>
  public static IrType NodeType { get; }

  /// <summary>The option of <see cref="IrIntrinsicOp.XmlParse"/> that binds the prefixes of names: an element or attribute whose prefix no <c>xmlns</c> declares fails the parse. Without it a name is the text written, its colon a character like any other.</summary>
  public const int Namespaces = 1;

  /// <summary>The option of <see cref="IrIntrinsicOp.XmlParse"/> that reads every external entity and external DTD as an empty text. Without it a document that refers to one fails the parse: nothing is ever fetched.</summary>
  public const int ExternalEntitiesEmpty = 2;

  /// <summary>The option of <see cref="IrIntrinsicOp.XmlParse"/> that refuses a document type declaration: a document with one fails the parse.</summary>
  public const int DoctypeRefused = 4;

  /// <summary>The charset of <see cref="IrIntrinsicOp.XmlParseEncoded"/> UTF-8.</summary>
  public const int Utf8 = 1;

  /// <summary>The charset UTF-16: big-endian bytes after the mark FE FF.</summary>
  public const int Utf16 = 2;

  /// <summary>The charset UTF-16BE: big-endian bytes without a mark.</summary>
  public const int Utf16BigEndian = 3;

  /// <summary>The charset UTF-16LE: little-endian bytes without a mark.</summary>
  public const int Utf16LittleEndian = 4;

  /// <summary>The charset ISO-8859-1.</summary>
  public const int Latin1 = 5;

  /// <summary>The charset US-ASCII.</summary>
  public const int Ascii = 6;

  /// <summary>The kind of an element.</summary>
  public const int Element = 1;

  /// <summary>The kind of a text, whitespace included.</summary>
  public const int Text = 3;

  /// <summary>The kind of a CDATA section.</summary>
  public const int CData = 4;

  /// <summary>The kind of a processing instruction.</summary>
  public const int ProcessingInstruction = 7;

  /// <summary>The kind of a comment.</summary>
  public const int Comment = 8;

  /// <summary>The kind of the document node.</summary>
  public const int DocumentNode = 9;

  /// <summary>The kind of a document type declaration.</summary>
  public const int DocumentTypeNode = 10;

  /// <summary>The operations on XML.</summary>
  public static IReadOnlyList<IrIntrinsicOp> Operations { get; } = [
    IrIntrinsicOp.XmlParse, IrIntrinsicOp.XmlFailed, IrIntrinsicOp.XmlRoot, IrIntrinsicOp.XmlKind, IrIntrinsicOp.XmlName, IrIntrinsicOp.XmlValue,
    IrIntrinsicOp.XmlParent, IrIntrinsicOp.XmlChildCount, IrIntrinsicOp.XmlChild, IrIntrinsicOp.XmlAttributeCount, IrIntrinsicOp.XmlAttributeName,
    IrIntrinsicOp.XmlAttributeValue, IrIntrinsicOp.XmlParseEncoded, IrIntrinsicOp.XmlRefusedEncoding
  ];

  private static readonly HashSet<IrIntrinsicOp> _operations = [.. Operations];

  /// <summary>Whether an operation is one on XML.</summary>
  /// <param name="op">The operation.</param>
  /// <returns><see langword="true"/> for one of <see cref="Operations"/>.</returns>
  public static bool IsXml(IrIntrinsicOp op) => _operations.Contains(op);

  /// <summary>The type of the result of an operation on XML.</summary>
  /// <param name="op">An operation of <see cref="Operations"/>.</param>
  /// <returns>The type.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The operation is none on XML.</exception>
  public static IrType ResultOf(IrIntrinsicOp op) => op switch {
    IrIntrinsicOp.XmlParse or IrIntrinsicOp.XmlParseEncoded => DocumentType,
    IrIntrinsicOp.XmlRefusedEncoding => IrType.String,
    IrIntrinsicOp.XmlFailed => IrType.Bool,
    IrIntrinsicOp.XmlRoot or IrIntrinsicOp.XmlChild => NodeType,
    IrIntrinsicOp.XmlKind or IrIntrinsicOp.XmlChildCount or IrIntrinsicOp.XmlAttributeCount => IrType.I32,
    IrIntrinsicOp.XmlName or IrIntrinsicOp.XmlValue or IrIntrinsicOp.XmlAttributeName or IrIntrinsicOp.XmlAttributeValue => IrType.String,
    IrIntrinsicOp.XmlParent => IrType.Optional(NodeType),
    _ => throw new ArgumentOutOfRangeException(nameof(op), op, "The operation is none on XML.")
  };

  /// <summary>The types of the operands of an operation on XML.</summary>
  /// <param name="op">An operation of <see cref="Operations"/>.</param>
  /// <returns>The types.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The operation is none on XML.</exception>
  public static IReadOnlyList<IrType> OperandsOf(IrIntrinsicOp op) => op switch {
    IrIntrinsicOp.XmlParse => [IrType.String, IrType.I32],
    IrIntrinsicOp.XmlParseEncoded => [IrType.String, IrType.I32, IrType.I32],
    IrIntrinsicOp.XmlFailed or IrIntrinsicOp.XmlRoot or IrIntrinsicOp.XmlRefusedEncoding => [DocumentType],
    IrIntrinsicOp.XmlChild or IrIntrinsicOp.XmlAttributeName or IrIntrinsicOp.XmlAttributeValue => [NodeType, IrType.I32],
    IrIntrinsicOp.XmlKind or IrIntrinsicOp.XmlName or IrIntrinsicOp.XmlValue or IrIntrinsicOp.XmlParent or IrIntrinsicOp.XmlChildCount or IrIntrinsicOp.XmlAttributeCount => [NodeType],
    _ => throw new ArgumentOutOfRangeException(nameof(op), op, "The operation is none on XML.")
  };

  /// <summary>An operation on XML of its operands.</summary>
  /// <param name="op">An operation of <see cref="Operations"/>.</param>
  /// <param name="operands">The operands.</param>
  /// <returns>The operation.</returns>
  public static IrIntrinsic Of(IrIntrinsicOp op, params IrExpr[] operands) => new(op, ResultOf(op), operands);

  /// <summary>Whether the operation is defined on the types, or <see langword="null"/> for an operation that is none on XML.</summary>
  internal static bool? Accepts(IrIntrinsicOp op, IrType result, IReadOnlyList<IrType> arguments) {
    if (!IsXml(op))
      return null;

    var operands = OperandsOf(op);
    return Is(result, ResultOf(op)) && arguments.Count == operands.Count && !operands.Where((operand, index) => !Is(arguments[index], operand)).Any();
  }

  /// <summary>Whether a type is the one an operation states: any string for a string.</summary>
  private static bool Is(IrType type, IrType stated) => stated.IsString ? type.IsString : type == stated;

  /// <summary>A class of the library that no module declares, with no members of its own.</summary>
  private static IrClassType Opaque(string name) {
    var type = new IrClassType(name) { IsLibrary = true, IsSealed = true };
    type.Inherit(null, []);
    type.Define([]);
    type.DefineMembers([], [], [], []);
    return type;
  }

}
