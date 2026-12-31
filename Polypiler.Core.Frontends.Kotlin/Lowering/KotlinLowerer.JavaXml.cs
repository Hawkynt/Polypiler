using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The reading of XML with <c>org.w3c.dom</c> and <c>javax.xml.parsers</c> (#2746), over the XML of the IR
/// (<see cref="IrXml"/>). Every node type of the DOM - <c>Node</c>, <c>Element</c>, <c>Document</c>,
/// <c>Text</c>, <c>CDATASection</c>, <c>Comment</c>, <c>CharacterData</c>, <c>ProcessingInstruction</c>,
/// <c>DocumentType</c> - is the IR's node, and a test or a cast of one compares its kind; a <c>NodeList</c>
/// is a class of the module over a list of nodes, which, since no document changes, sees what a live one would. The factory and the
/// builder are classes of the module that hold the options of the parse: namespaces, and whether every
/// external entity reads as an empty text, which is what an entity resolver of the one shape
/// <c>{ _, _ -> InputSource(StringReader("")) }</c> asks for. <c>parse(InputSource(StringReader(text)))</c>
/// parses the text, and a malformed one throws the module's <c>SAXParseException</c>
/// (<see cref="SaxPrelude"/>). Changing a document, the attributes as nodes, the names of namespaces, the
/// position of an error and its message are refused by name.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Types

  /// <summary>The types of <c>org.w3c.dom</c> that are a node, each with the kinds of nodes it holds; <see langword="null"/> for every kind.</summary>
  private static readonly Dictionary<string, int[]?> _domNodeTypes = new(StringComparer.Ordinal) {
    ["Node"] = null,
    ["Element"] = [IrXml.Element],
    ["Document"] = [IrXml.DocumentNode],
    ["Text"] = [IrXml.Text, IrXml.CData],
    ["CDATASection"] = [IrXml.CData],
    ["Comment"] = [IrXml.Comment],
    ["CharacterData"] = [IrXml.Text, IrXml.CData, IrXml.Comment],
    ["ProcessingInstruction"] = [IrXml.ProcessingInstruction],
    ["DocumentType"] = [IrXml.DocumentTypeNode]
  };

  /// <summary>The class of the factories, made at the first use.</summary>
  private Container? _builderFactory;

  /// <summary>The class of the builders, made at the first use.</summary>
  private Container? _documentBuilder;

  /// <summary>The class of the <c>NodeList</c>s, made at the first use.</summary>
  private Container? _nodeList;

  /// <summary>Whether the module declares the exceptions of <c>org.xml.sax</c> of <see cref="SaxPrelude"/>.</summary>
  private bool _saxDeclared;

  /// <summary>Whether a simple name stands for the class of a package of that name: imported by its name or with the package's <c>*</c>.</summary>
  private bool Imports(string package, string name) => this._imports.Any(import => import == package + "." + name || import == package + ".*");

  /// <summary>The name of a node type of <c>org.w3c.dom</c> a name stands for, qualified or imported; <see langword="null"/> for any other.</summary>
  private string? DomTypeName(string name) {
    const string package = "org.w3c.dom.";
    if (name.StartsWith(package, StringComparison.Ordinal))
      return _domNodeTypes.ContainsKey(name[package.Length..]) ? name[package.Length..] : null;

    return _domNodeTypes.ContainsKey(name) && this.Imports("org.w3c.dom", name) && this.TypeNamed(name) is null ? name : null;
  }

  /// <summary>Whether a name stands for the class of <c>javax.xml.parsers</c> of that name.</summary>
  private bool IsParsersName(string name, string simple)
    => name == "javax.xml.parsers." + simple || name == simple && this.Imports("javax.xml.parsers", simple) && this.TypeNamed(name) is null;

  /// <summary>The type of a name of a class of the DOM the subset has, or <see langword="null"/>.</summary>
  private IrType? JavaXmlTypeNamed(KTypeRef type) {
    if (type.Arguments.Count > 0)
      return null;

    if (this.DomTypeName(type.Name) is not null)
      return IrXml.NodeType;

    if (type.Name is "NodeList" && this.Imports("org.w3c.dom", "NodeList") && this.TypeNamed(type.Name) is null || type.Name == "org.w3c.dom.NodeList")
      return this.NodeListType(type);

    if (this.IsParsersName(type.Name, "DocumentBuilderFactory"))
      return IrType.Object(this.FactoryClass(type).Type!);

    if (this.IsParsersName(type.Name, "DocumentBuilder"))
      return IrType.Object(this.BuilderClass(type).Type!);

    return null;
  }

  /// <summary>The type of the nodes a <c>NodeList</c> holds.</summary>
  private static IrType Nodes => IrType.List(IrXml.NodeType);

  /// <summary>
  /// The type of a <c>NodeList</c>: a class of its nodes and of the node whose children they are, <see langword="null"/> for those of
  /// <c>getElementsByTagName</c>. Its equality is the identity the JDK's lists have (<see cref="NodeListEquals"/>).
  /// </summary>
  private IrType NodeListType(KNode at) => IrType.Object((this._nodeList ??= this.LibraryClass("NodeList", [
    ("nodes", TypeRef("List", TypeRef("org.w3c.dom.Node")), Nodes), ("owner", TypeRef("org.w3c.dom.Node") with { Nullable = true }, IrType.Optional(IrXml.NodeType))
  ], at)).Type!);

  /// <summary>Whether a type is that of a <c>NodeList</c>.</summary>
  private bool IsNodeList(IrType type) => this._nodeList is { } made && type == IrType.Object(made.Type!);

  /// <summary>The nodes a <c>NodeList</c> holds.</summary>
  private IrExpr NodesOf(IrExpr list) => new IrFieldLoad(list, this._nodeList!.Fields[0]);

  private IrNew NewNodeList(IrExpr nodes, IrExpr owner) => new(IrType.Object(this._nodeList!.Type!), this._nodeList.Type!.Constructors[0], [nodes, owner]);

  private Container FactoryClass(KNode at) => this._builderFactory ??= this.LibraryClass("DocumentBuilderFactory", [("options", TypeRef("Int"), IrType.I32)], at, ["options"]);

  private Container BuilderClass(KNode at) => this._documentBuilder ??= this.LibraryClass("DocumentBuilder", [("options", TypeRef("Int"), IrType.I32)], at, ["options"]);

  private bool IsFactory(IrType type) => this._builderFactory is { } made && type == IrType.Object(made.Type!);

  private bool IsBuilder(IrType type) => this._documentBuilder is { } made && type == IrType.Object(made.Type!);

  #endregion

  #region The exceptions of org.xml.sax

  /// <summary>
  /// The exceptions a parse throws, as classes of the module: <c>SAXParseException</c> is a
  /// <c>SAXException</c>, which is an <c>Exception</c>, as in <c>org.xml.sax</c>.
  /// </summary>
  private const string SaxPrelude = """
    open class SAXException(message: String) : Exception(message)
    open class SAXParseException(message: String) : SAXException(message)
    """;

  /// <summary>The files with the exceptions of <c>org.xml.sax</c> declared in the first, where a file imports the parsers or SAX and none declares them.</summary>
  private List<KFile> WithSaxExceptions(List<KFile> files) {
    var imports = files.SelectMany(file => file.Imports);
    if (!imports.Any(import => import.StartsWith("javax.xml.parsers.", StringComparison.Ordinal) || import.StartsWith("org.xml.sax.", StringComparison.Ordinal))
        || files.SelectMany(file => file.Declarations).Any(declaration => declaration is KClass { Name: "SAXException" or "SAXParseException" }))
      return files;

    this._saxDeclared = true;
    var prelude = KotlinParser.Parse(SaxPrelude, 0);
    return [files[0] with { Declarations = [.. files[0].Declarations, .. prelude.Declarations] }, .. files.Skip(1)];
  }

  /// <summary>Whether a type is one of the exceptions of <see cref="SaxPrelude"/>.</summary>
  private bool IsSaxException(IrType type)
    => this._saxDeclared && this.ContainerOf(type) is { Name: "SAXException" or "SAXParseException" };

  /// <summary>The members of an exception of SAX that have no equivalent: the position the JDK's parser reports and its message.</summary>
  private static readonly HashSet<string> _saxRefused = [
    "lineNumber", "columnNumber", "systemId", "publicId", "message", "localizedMessage", "exception",
    "getLineNumber", "getColumnNumber", "getSystemId", "getPublicId", "getMessage", "getLocalizedMessage", "getException"
  ];

  private static KotlinRefusal SaxMemberRefused(KNode at, string name)
    => Refuse(KotlinFrontend.Function, at, $"the member '{name}' of a SAXException is outside the imported subset: the position and the message of an error are the JDK parser's own");

  #endregion

  #region Constants and static members

  /// <summary><c>Node.ELEMENT_NODE</c> and the other kinds, and <c>XMLConstants.FEATURE_SECURE_PROCESSING</c>; <see langword="null"/> for any other member.</summary>
  private IrExpr? JavaXmlConstant(KMember member) {
    if (member.Receiver is not KName { Name: var owner } || this.Scope.Find(owner) is not null)
      return null;

    if (owner == "Node" && this.DomTypeName(owner) is not null)
      return NodeKindConstant(member.Name) is { } kind
        ? new IrConst(IrType.I16, kind)
        : throw Refuse(KotlinFrontend.Function, member, $"the member '{member.Name}' of org.w3c.dom.Node is outside the imported subset");

    if (owner == "XMLConstants" && this.Imports("javax.xml", owner) && this.TypeNamed(owner) is null)
      return member.Name == "FEATURE_SECURE_PROCESSING"
        ? new IrStrConst(SecureProcessing)
        : throw Refuse(KotlinFrontend.Function, member, $"the member '{member.Name}' of javax.xml.XMLConstants is outside the imported subset");

    return null;
  }

  /// <summary>The URI of Xerces' feature that refuses a document type declaration.</summary>
  private const string DisallowDoctype = "http://apache.org/xml/features/disallow-doctype-decl";

  /// <summary>The URI of the feature of secure processing.</summary>
  private const string SecureProcessing = "http://javax.xml.XMLConstants/feature/secure-processing";

  /// <summary>The value of a constant of the kinds of <c>org.w3c.dom.Node</c>, or <see langword="null"/>.</summary>
  private static int? NodeKindConstant(string name) => name switch {
    "ELEMENT_NODE" => 1,
    "ATTRIBUTE_NODE" => 2,
    "TEXT_NODE" => 3,
    "CDATA_SECTION_NODE" => 4,
    "ENTITY_REFERENCE_NODE" => 5,
    "ENTITY_NODE" => 6,
    "PROCESSING_INSTRUCTION_NODE" => 7,
    "COMMENT_NODE" => 8,
    "DOCUMENT_NODE" => 9,
    "DOCUMENT_TYPE_NODE" => 10,
    "DOCUMENT_FRAGMENT_NODE" => 11,
    "NOTATION_NODE" => 12,
    _ => null
  };

  /// <summary><c>DocumentBuilderFactory.newInstance()</c>, <c>newDefaultInstance()</c> and <c>newNSInstance()</c>; <see langword="null"/> for any other call.</summary>
  private IrExpr? JavaXmlStaticCall(KMember member, KCall call) {
    if (member.Receiver is not KName { Name: var owner } || this.Scope.Find(owner) is not null || !this.IsParsersName(owner, "DocumentBuilderFactory"))
      return null;

    if (call.Arguments.Count > 0 || call.Trailing is not null || member.Name is not ("newInstance" or "newDefaultInstance" or "newNSInstance"))
      throw Refuse(KotlinFrontend.Function, call, $"DocumentBuilderFactory.{member.Name} of {call.Arguments.Count} arguments is outside the imported subset: a factory is made by newInstance(), newDefaultInstance() or newNSInstance()");

    var type = this.FactoryClass(call).Type!;
    return new IrNew(IrType.Object(type), type.Constructors[0], [Integer(member.Name == "newNSInstance" ? IrXml.Namespaces : 0)]);
  }

  #endregion

  #region Type tests and casts

  /// <summary>Whether a value is a node, or a nullable one.</summary>
  private static bool IsNodeValue(IrExpr value) => value.Type == IrXml.NodeType || value.Type == IrType.Optional(IrXml.NodeType);

  /// <summary><c>x is Element</c> and the tests of the other node types; <see langword="null"/> for a type of no node.</summary>
  private IrExpr? DomTypeTest(KIs test)
    => this.DomTypeName(test.Type.Name) is null ? null : this.DomTypeTest(this.Expression(test.Value, null), test.Type, test.Negated, test);

  /// <summary>A value tested for a node type, by <c>is</c> or by a branch of <c>when</c>; <see langword="null"/> for a type of no node.</summary>
  private IrExpr? DomTypeTest(IrExpr value, KTypeRef type, bool negated, KNode at) {
    if (this.DomTypeName(type.Name) is not { } name)
      return null;

    if (!IsNodeValue(value))
      throw Refuse(KotlinFrontend.Type, at, $"a test of a {Spelled(value.Type)} for the node type '{name}' is outside the imported subset: it tests nodes");

    IrExpr result;
    if (value.Type.IsOptional) {
      var held = this.Once(value, "tested");
      result = new IrConditional(new IrIsNone(held), new IrConst(IrType.Bool, type.Nullable ? 1 : 0), this.KindIs(new IrUnwrap(held) { IsTested = true }, name));
    } else {
      result = this.KindIs(value, name);
    }

    return negated ? Not(result) : result;
  }

  /// <summary><c>x as Element</c>, <c>x as? Element</c> and <c>x as Element?</c>, and so of the other node types; <see langword="null"/> for a type of no node.</summary>
  private IrExpr? DomCast(KAs cast) {
    if (this.DomTypeName(cast.Type.Name) is not { } name)
      return null;

    var value = this.Expression(cast.Value, null);
    if (!IsNodeValue(value))
      throw Refuse(KotlinFrontend.Type, cast, $"a cast of a {Spelled(value.Type)} to the node type '{name}' is outside the imported subset: it casts nodes");

    var type = IrXml.NodeType;
    var optional = IrType.Optional(type);
    var failure = new IrThrowExpression(type, this.NewException(IrExceptionClass.InvalidCastException, $"the node is no {name}"));
    if (!cast.Safe && !cast.Type.Nullable) {
      var node = this.Once(this.Value(value), "cast");
      return new IrConditional(this.KindIs(node, name), node, failure);
    }

    var held = this.Once(value, "cast");
    IrExpr reference = held.Type.IsOptional ? new IrUnwrap(held) { IsTested = true } : held;
    if (cast.Safe) {
      var test = held.Type.IsOptional ? Binary(IrBinaryOp.LogicalAnd, Not(new IrIsNone(held)), this.KindIs(reference, name)) : this.KindIs(reference, name);
      return new IrConditional(test, new IrSome(reference), new IrNone(optional));
    }

    var kept = new IrConditional(this.KindIs(reference, name), new IrSome(reference), new IrThrowExpression(optional, failure.Exception));
    return held.Type.IsOptional ? new IrConditional(new IrIsNone(held), new IrNone(optional), kept) : kept;
  }

  /// <summary>Whether a node is of a node type: of one of its kinds; every node is a <c>Node</c>.</summary>
  private IrExpr KindIs(IrExpr node, string type) => _domNodeTypes[type] switch {
    null => True,
    [var kind] => Binary(IrBinaryOp.Equal, Kind(node), Integer(kind)),
    var kinds => new IrCall(this.KindAmong(type, kinds), IrType.Bool, [node])
  };

  /// <summary>The helper that tests a node for a type of several kinds.</summary>
  private string KindAmong(string type, int[] kinds) => this.Helper("java xml is " + type, IrType.Bool, [new IrLocal("node", IrXml.NodeType)], parameters => {
    var kind = new IrLocal("kind", IrType.I32);
    var test = kinds.Select(each => Binary(IrBinaryOp.Equal, Local(kind), Integer(each))).Aggregate((left, right) => Binary(IrBinaryOp.LogicalOr, left, right));
    return [new IrDeclare(kind, Kind(Local(parameters[0]))), new IrReturn(test)];
  });

  #endregion

  #region Members

  /// <summary>
  /// A property of a node, a <c>NodeList</c>, a factory or a builder, or of an exception of SAX it refuses;
  /// <see langword="null"/> for a receiver of none of these types.
  /// </summary>
  private IrExpr? JavaXmlRead(IrExpr receiver, KMember member) {
    if (this.IsSaxException(receiver.Type) && _saxRefused.Contains(member.Name))
      throw SaxMemberRefused(member, member.Name);

    if (this.IsNodeList(receiver.Type))
      return member.Name == "length" ? Count(this.NodesOf(receiver)) : this.ExtensionRead(receiver, member) ?? throw DomMemberRefused(member, member.Name);

    if (this.IsFactory(receiver.Type) || this.IsBuilder(receiver.Type))
      return member.Name == "isNamespaceAware"
        ? Binary(IrBinaryOp.NotEqual, Binary(IrBinaryOp.And, this.Options(receiver), Integer(IrXml.Namespaces)), Integer(0))
        : this.ExtensionRead(receiver, member) ?? throw ParserMemberRefused(member, receiver, member.Name);

    if (receiver.Type != IrXml.NodeType)
      return null;

    return this.NodeProperty(receiver, member.Name, member) ?? this.ExtensionRead(receiver, member) ?? throw DomMemberRefused(member, member.Name);
  }

  /// <summary>A property of a node, or <see langword="null"/> for a name it has none of.</summary>
  private IrExpr? NodeProperty(IrExpr node, string name, KNode at) {
    IrExpr Of(IrIntrinsicOp op) => IrXml.Of(op, node);
    IrExpr Call(Func<string> helper, IrType type) => new IrCall(helper(), type, [node]);
    var optional = IrType.Optional(IrXml.NodeType);
    switch (name) {
      case "nodeType":
        return new IrConvert(IrType.I16, Kind(node));
      case "nodeName" or "tagName" or "target":
        return Of(IrIntrinsicOp.XmlName);
      case "data":
        return Of(IrIntrinsicOp.XmlValue);
      case "nodeValue":
        return Call(this.NodeValue, IrType.Optional(IrType.String));
      case "textContent":
        return Call(this.TextContent, IrType.Optional(IrType.String));
      case "childNodes":
        return this.ChildNodes(node, at);
      case "parentNode":
        return Of(IrIntrinsicOp.XmlParent);
      case "ownerDocument":
        return Call(this.OwnerDocument, optional);
      case "documentElement":
        return Call(() => this.FirstOfKind(IrXml.Element), optional);
      case "doctype":
        return Call(() => this.FirstOfKind(IrXml.DocumentTypeNode), optional);
      case "firstChild":
        return Call(() => this.EndChild(true), optional);
      case "lastChild":
        return Call(() => this.EndChild(false), optional);
      case "nextSibling":
        return Call(() => this.Sibling(1), optional);
      case "previousSibling":
        return Call(() => this.Sibling(-1), optional);
      case "localName" or "namespaceURI" or "prefix" or "baseURI":
        throw Refuse(KotlinFrontend.Function, at, $"the member '{name}' of org.w3c.dom.Node is outside the imported subset: the names of namespaces are not modelled");
      case "attributes":
        throw Refuse(KotlinFrontend.Function, at, "the member 'attributes' of org.w3c.dom.Node is outside the imported subset: read an attribute with getAttribute or hasAttribute");
      default:
        return null;
    }
  }

  /// <summary>
  /// A call of a function of a node, a <c>NodeList</c>, a factory or a builder, or of an exception of SAX
  /// it refuses; <see langword="null"/> for a receiver of none of these types.
  /// </summary>
  private IrExpr? JavaXmlCall(IrExpr receiver, KMember member, KCall call) {
    if (this.IsSaxException(receiver.Type) && _saxRefused.Contains(member.Name))
      throw SaxMemberRefused(call, member.Name);

    var arguments = call.Arguments;
    if (this.IsNodeList(receiver.Type))
      return (member.Name, arguments.Count, call.Trailing) switch {
        ("item", 1, null) => new IrCall(this.NodeItem(), IrType.Optional(IrXml.NodeType), [this.NodesOf(receiver), this.Coerce(this.Expression(arguments[0], IrType.I32), IrType.I32, arguments[0])]),
        ("getLength", 0, null) => Count(this.NodesOf(receiver)),
        _ => this.ExtensionCall(receiver, member, call) ?? throw DomMemberRefused(call, member.Name)
      };

    if (this.IsFactory(receiver.Type))
      return this.FactoryCall(receiver, member, call) ?? this.ExtensionCall(receiver, member, call) ?? throw ParserMemberRefused(call, receiver, member.Name);

    if (this.IsBuilder(receiver.Type))
      return this.BuilderCall(receiver, member, call) ?? this.ExtensionCall(receiver, member, call) ?? throw ParserMemberRefused(call, receiver, member.Name);

    if (receiver.Type != IrXml.NodeType)
      return null;

    return this.NodeCall(receiver, member, call) ?? this.ExtensionCall(receiver, member, call) ?? throw DomMemberRefused(call, member.Name);
  }

  /// <summary>The functions of a node that change a document, each refused by name.</summary>
  private static readonly HashSet<string> _domMutations = [
    "appendChild", "removeChild", "insertBefore", "replaceChild", "setAttribute", "setAttributeNS", "removeAttribute", "removeAttributeNS",
    "setAttributeNode", "removeAttributeNode", "setTextContent", "setNodeValue", "setData", "appendData", "insertData", "deleteData", "replaceData",
    "splitText", "createElement", "createElementNS", "createTextNode", "createComment", "createCDATASection", "createProcessingInstruction",
    "createAttribute", "createDocumentFragment", "cloneNode", "importNode", "adoptNode", "renameNode", "normalizeDocument", "setIdAttribute",
    "setUserData", "setPrefix", "setXmlStandalone", "setXmlVersion", "setDocumentURI"
  ];

  /// <summary>A function of a node, or <see langword="null"/> for a name it has none of.</summary>
  private IrExpr? NodeCall(IrExpr node, KMember member, KCall call) {
    var arguments = call.Arguments;
    if (_domMutations.Contains(member.Name))
      throw Refuse(KotlinFrontend.Function, call, $"the member '{member.Name}' of org.w3c.dom changes a document, which is outside the imported subset: a parsed document is read only");

    if (call.Trailing is not null || arguments.Any(argument => argument is KNamedArgument or KSpread))
      return null;

    IrExpr Text(int index) => this.Coerce(this.Expression(arguments[index], IrType.String), IrType.String, arguments[index]);
    switch (member.Name, arguments.Count) {
      case ("getAttribute", 1):
        return new IrCall(this.AttributeValue(), IrType.String, [node, Text(0)]);
      case ("hasAttribute", 1):
        return new IrCall(this.AttributePresent(), IrType.Bool, [node, Text(0)]);
      case ("hasAttributes", 0):
        return Binary(IrBinaryOp.Greater, IrXml.Of(IrIntrinsicOp.XmlAttributeCount, node), Integer(0));
      case ("hasChildNodes", 0):
        return Binary(IrBinaryOp.Greater, IrXml.Of(IrIntrinsicOp.XmlChildCount, node), Integer(0));
      case ("getElementsByTagName", 1):
        return this.ElementsByTagName(node, Text(0), call);
      case ("normalize", 0):
        // A parsed document is normal already: no text node is empty, and no two are adjacent.
        return this.Unchanged(node);
      case ("isSameNode", 1): {
        var other = this.Value(this.Expression(arguments[0], IrXml.NodeType));
        return other.Type == IrXml.NodeType
          ? new IrReferenceEquals(node, other)
          : throw Refuse(KotlinFrontend.Function, arguments[0], $"isSameNode of a {Spelled(other.Type)}, which is no Node, is outside the imported subset");
      }
      case (var name, 0) when name.Length > 3 && name.StartsWith("get", StringComparison.Ordinal) && char.IsAsciiLetterUpper(name[3]):
        return this.NodeProperty(node, char.ToLowerInvariant(name[3]) + name[4..], call);
      case ("getAttributeNS" or "hasAttributeNS" or "getElementsByTagNameNS" or "getAttributeNode" or "getAttributeNodeNS" or "lookupNamespaceURI" or "lookupPrefix" or "isDefaultNamespace", _):
        throw Refuse(KotlinFrontend.Function, call, $"the member '{member.Name}' of org.w3c.dom is outside the imported subset: the names of namespaces and the attributes as nodes are not modelled");
      default:
        return null;
    }
  }

  /// <summary>A function of a factory, or <see langword="null"/> for a name it has none of.</summary>
  private IrExpr? FactoryCall(IrExpr factory, KMember member, KCall call) {
    var arguments = call.Arguments;
    if (call.Trailing is not null || arguments.Any(argument => argument is KNamedArgument or KSpread))
      return null;

    switch (member.Name, arguments.Count) {
      case ("setNamespaceAware", 1): {
        var aware = this.Coerce(this.Expression(arguments[0], IrType.Bool), IrType.Bool, arguments[0]);
        return new IrCall(this.OptionSet(this.FactoryClass(call), IrXml.Namespaces), IrType.Void, [factory, aware]);
      }
      case ("isNamespaceAware", 0):
        return Binary(IrBinaryOp.NotEqual, Binary(IrBinaryOp.And, this.Options(factory), Integer(IrXml.Namespaces)), Integer(0));
      case ("setFeature", 2) when arguments[0] is KString { Value: SecureProcessing } || this.IsSecureProcessing(arguments[0]): {
        // The limits of secure processing concern documents far larger than the JDK's defaults let through, and the
        // access to external files it closes is closed here anyway: no option of the parse changes.
        var value = this.Coerce(this.Expression(arguments[1], IrType.Bool), IrType.Bool, arguments[1]);
        return this.Unchanged(factory, value);
      }
      case ("setFeature", 2) when arguments[0] is KString { Value: DisallowDoctype }: {
        // Xerces' feature: a document with a document type declaration is a SAXParseException.
        var refused = this.Coerce(this.Expression(arguments[1], IrType.Bool), IrType.Bool, arguments[1]);
        return new IrCall(this.OptionSet(this.FactoryClass(call), IrXml.DoctypeRefused), IrType.Void, [factory, refused]);
      }
      case ("setFeature", 2):
        throw Refuse(KotlinFrontend.Function, call, "a feature of DocumentBuilderFactory but XMLConstants.FEATURE_SECURE_PROCESSING and disallow-doctype-decl is outside the imported subset");
      case ("setValidating" or "setIgnoringComments" or "setCoalescing" or "setIgnoringElementContentWhitespace" or "setXIncludeAware", 1) when arguments[0] is KBoolean { Value: false }:
      case ("setExpandEntityReferences", 1) when arguments[0] is KBoolean { Value: true }:
        return this.Unchanged(factory);
      case ("setValidating" or "setIgnoringComments" or "setCoalescing" or "setIgnoringElementContentWhitespace" or "setXIncludeAware" or "setExpandEntityReferences", 1):
        throw Refuse(KotlinFrontend.Function, call, $"{member.Name} of anything but the default is outside the imported subset");
      case ("newDocumentBuilder", 0): {
        var type = this.BuilderClass(call).Type!;
        return new IrNew(IrType.Object(type), type.Constructors[0], [this.Options(factory)]);
      }
      default:
        return null;
    }
  }

  /// <summary>
  /// <c>factory.apply { … }</c> and <c>builder.apply { … }</c>: the receiver evaluated once, the lambda
  /// inlined with it as <c>this</c>, the receiver the result.
  /// </summary>
  private IrExpr ParserApplied(KMember member, KLambda lambda) {
    var value = this.Value(this.Expression(member.Receiver, null));
    var holder = this.NewLocal("receiver", value.Type);
    this._pending.Add(new IrDeclare(holder, value));
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    using (this.Receiving(holder))
      this.Inline(lambda, "apply", [], IrType.Void, statements);

    this.Restore(saved, statements);
    return Local(holder);
  }

  /// <summary>
  /// <c>factory.isNamespaceAware = value</c>, and <c>isNamespaceAware = value</c> in a lambda whose receiver
  /// is a factory: <c>setNamespaceAware(value)</c>. <see langword="false"/> for any other assignment.
  /// </summary>
  private bool FactoryPropertyStore(KAssignment assignment, List<IrStmt> into) {
    IrExpr factory;
    switch (assignment.Target) {
      case KName { Name: "isNamespaceAware" } name when this._this is { } self && this.IsFactory(self.Type) && this.Scope.Find(name.Name) is null:
        factory = Local(self);
        break;
      case KMember { Name: "isNamespaceAware", Safe: false } member when this.ProbedType(member.Receiver) is { } type && this.IsFactory(type):
        factory = this.Once(this.Expression(member.Receiver, null), "factory");
        break;
      default:
        return false;
    }

    var aware = this.Coerce(this.Expression(assignment.Value, IrType.Bool), IrType.Bool, assignment.Value);
    this.Flush(into);
    into.Add(new IrExprStmt(new IrCall(this.OptionSet(this.FactoryClass(assignment), IrXml.Namespaces), IrType.Void, [factory, aware])));
    return true;
  }

  /// <summary>Whether an argument is <c>XMLConstants.FEATURE_SECURE_PROCESSING</c>.</summary>
  private bool IsSecureProcessing(KExpression argument)
    => argument is KMember { Receiver: KName { Name: "XMLConstants" } owner, Name: "FEATURE_SECURE_PROCESSING" } && this.Scope.Find(owner.Name) is null
      && this.Imports("javax.xml", "XMLConstants") && this.TypeNamed(owner.Name) is null;

  /// <summary>A function of a builder, or <see langword="null"/> for a name it has none of.</summary>
  private IrExpr? BuilderCall(IrExpr builder, KMember member, KCall call) {
    var arguments = call.Arguments;
    var lambda = call.Trailing ?? (arguments is [KLambda given] ? given : null);
    switch (member.Name) {
      case "setEntityResolver" when lambda is not null || arguments is [KNull]:
        if (lambda is not null && !IsEmptyResolver(lambda))
          throw Refuse(KotlinFrontend.Function, call, "an entity resolver but { _, _ -> InputSource(StringReader(\"\")) }, which reads every external entity as an empty text, is outside the imported subset: nothing is ever fetched");

        return new IrCall(this.OptionSet(this.BuilderClass(call), IrXml.ExternalEntitiesEmpty), IrType.Void, [builder, new IrConst(IrType.Bool, lambda is not null ? 1 : 0)]);
      case "setErrorHandler" when arguments is [KNull] && call.Trailing is null:
        // Without a handler the JDK's parser reports nothing but the exception it throws.
        return this.Unchanged(builder);
      case "isNamespaceAware" when arguments.Count == 0 && call.Trailing is null:
        return Binary(IrBinaryOp.NotEqual, Binary(IrBinaryOp.And, this.Options(builder), Integer(IrXml.Namespaces)), Integer(0));
      case "parse" when call.Trailing is null && arguments is [var source]:
        return this.Parse(builder, source);
      default:
        return null;
    }
  }

  /// <summary>Whether a lambda is <c>{ _, _ -&gt; InputSource(StringReader("")) }</c>.</summary>
  private bool IsEmptyResolver(KLambda lambda)
    => lambda is { Parameters.Count: 2, Body: [KExpressionStatement { Expression: var result }] } && this.StringSource(result) is KString { Value: "" };

  /// <summary>The text of <c>InputSource(StringReader(text))</c>, or <see langword="null"/> for any other expression.</summary>
  private KExpression? StringSource(KExpression expression)
    => expression is KCall { Callee: KName { Name: "InputSource" }, Arguments: [KCall { Callee: KName { Name: "StringReader" }, Arguments: [var text], Trailing: null }], Trailing: null }
      && this.Imports("org.xml.sax", "InputSource") && this.Imports("java.io", "StringReader") && this.TypeNamed("InputSource") is null && this.TypeNamed("StringReader") is null
      && text is not (KNamedArgument or KSpread)
        ? text : null;

  /// <summary>
  /// <c>builder.parse(InputSource(StringReader(text)))</c>, and <c>builder.parse(text.byteInputStream(charset))</c>
  /// of one of the six charsets every JDK has: the document node of the text, read from the bytes as the JDK's
  /// parser reads them; the module's <c>SAXParseException</c> where it is malformed, and an <c>IOException</c>
  /// named by the encoding where the bytes declare one outside the six.
  /// </summary>
  private IrExpr Parse(IrExpr builder, KExpression source) {
    IrExpr document;
    if (this.StringSource(source) is { } given) {
      document = IrXml.Of(IrIntrinsicOp.XmlParse, this.Coerce(this.Expression(given, IrType.String), IrType.String, given), this.Options(builder));
    } else if (this.ByteSource(source) is var (text, charset)) {
      var value = this.Coerce(this.Expression(text, IrType.String), IrType.String, text);
      document = IrXml.Of(IrIntrinsicOp.XmlParseEncoded, value, Integer(charset), this.Options(builder));
    } else {
      throw Refuse(KotlinFrontend.Function, source, "DocumentBuilder.parse of anything but InputSource(StringReader(text)) or text.byteInputStream() is outside the imported subset: a file, a stream or a URI is decoded by bytes the module does not hold");
    }

    return new IrCall(this.ParseHelper(source), IrXml.NodeType, [document]);
  }

  /// <summary>The charsets of <c>kotlin.text.Charsets</c> and <c>java.nio.charset.StandardCharsets</c> every JDK has, with the IR's constant of each.</summary>
  private static readonly Dictionary<string, int> _xmlCharsets = new(StringComparer.Ordinal) {
    ["UTF_8"] = IrXml.Utf8, ["UTF_16"] = IrXml.Utf16, ["UTF_16BE"] = IrXml.Utf16BigEndian, ["UTF_16LE"] = IrXml.Utf16LittleEndian,
    ["ISO_8859_1"] = IrXml.Latin1, ["US_ASCII"] = IrXml.Ascii
  };

  /// <summary>
  /// The text and the charset of <c>text.byteInputStream()</c>, UTF-8, or of <c>text.byteInputStream(Charsets.X)</c>;
  /// <see langword="null"/> for any other expression.
  /// </summary>
  private (KExpression Text, int Charset)? ByteSource(KExpression expression) {
    if (expression is not KCall { Callee: KMember { Name: "byteInputStream", Safe: false } member, Trailing: null } call || call.Arguments.Count > 1)
      return null;

    if (call.Arguments is not [var charset])
      return (member.Receiver, IrXml.Utf8);

    return charset is KMember { Receiver: KName { Name: "Charsets" or "StandardCharsets" } or KMember { Name: "Charsets" or "StandardCharsets" }, Name: var name } named
        && (named.Receiver is not KName { Name: var owner } || this.Scope.Find(owner) is null && this.TypeNamed(owner) is null)
        && _xmlCharsets.TryGetValue(name, out var known)
      ? (member.Receiver, known)
      : throw Refuse(KotlinFrontend.Function, charset, "DocumentBuilder.parse of the bytes of a charset but US-ASCII, ISO-8859-1, UTF-8, UTF-16, UTF-16BE and UTF-16LE of Charsets or StandardCharsets is outside the imported subset: only those six are in every JDK");
  }

  private IrExpr Options(IrExpr holder) => new IrFieldLoad(holder, this.ContainerOf(holder.Type)!.Fields[0]);

  private static KotlinRefusal DomMemberRefused(KNode at, string name)
    => Refuse(KotlinFrontend.Function, at, $"the member '{name}' of org.w3c.dom is outside the imported subset");

  private KotlinRefusal ParserMemberRefused(KNode at, IrExpr receiver, string name)
    => Refuse(KotlinFrontend.Function, at, $"the member '{name}' of javax.xml.parsers.{(this.IsFactory(receiver.Type) ? "DocumentBuilderFactory" : "DocumentBuilder")} is outside the imported subset");

  #endregion

  #region Helpers

  private static IrExpr Kind(IrExpr node) => IrXml.Of(IrIntrinsicOp.XmlKind, node);

  private static IrExpr Equal(IrExpr left, int right) => Binary(IrBinaryOp.Equal, left, Integer(right));

  private static IrExpr SameText(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [left, right]);

  /// <summary>A loop of an index from 0 below a count.</summary>
  private static IrStmt[] Counting(IrLocal index, IrExpr count, params IrStmt[] body)
    => [new IrDeclare(index, Integer(0)), new IrWhile(Binary(IrBinaryOp.Less, Local(index), count), new IrBlock([.. body, Increment(index)]))];

  /// <summary>
  /// The document node of a parse; a <c>SAXParseException</c> where it failed, and before that an
  /// <c>IOException</c> whose message is the encoding the bytes declare where it is none of the six.
  /// </summary>
  private string ParseHelper(KNode at) {
    var exception = this.Expression(new KCall(new KName("SAXParseException") { At = at.At }, [new KString("The text is no well-formed XML document.") { At = at.At }], null) { At = at.At }, null);
    return this.Helper("java xml parse", IrXml.NodeType, [new IrLocal("document", IrXml.DocumentType)], parameters => {
      var refused = new IrLocal("refused", IrType.String);
      var unsupported = this.NewException(IrExceptionClass.IoError, Local(refused));
      return [
        new IrDeclare(refused, IrXml.Of(IrIntrinsicOp.XmlRefusedEncoding, Local(parameters[0]))),
        new IrIf(Binary(IrBinaryOp.NotEqual, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [Local(refused)]), Integer(0)), new IrBlock([new IrThrow(unsupported)]), null),
        new IrIf(IrXml.Of(IrIntrinsicOp.XmlFailed, Local(parameters[0])), new IrBlock([new IrThrow(exception)]), null),
        new IrReturn(IrXml.Of(IrIntrinsicOp.XmlRoot, Local(parameters[0])))
      ];
    });
  }

  /// <summary>A function that sets or clears a bit of the options of a factory or a builder.</summary>
  private string OptionSet(Container holder, int bit) => this.Helper($"java xml set {holder.Name} {bit}", IrType.Void,
    [new IrLocal("holder", IrType.Object(holder.Type!)), new IrLocal("value", IrType.Bool)], parameters => {
      var options = new IrFieldLoad(Local(parameters[0]), holder.Fields[0]);
      var set = Binary(IrBinaryOp.Or, options, Integer(bit));
      var cleared = Binary(IrBinaryOp.And, options, Integer(~bit));
      return [new IrFieldStore(Local(parameters[0]), holder.Fields[0], new IrConditional(Local(parameters[1]), set, cleared)), new IrReturn(null)];
    });

  /// <summary>A function of no effect, for a call that changes nothing here; its arguments are evaluated.</summary>
  private IrExpr Unchanged(params IrExpr[] arguments) {
    var parameters = arguments.Select((argument, index) => new IrLocal("value" + index, argument.Type)).ToList();
    var name = this.Helper("java xml unchanged " + string.Join(" ", parameters.Select(parameter => parameter.Type)), IrType.Void, parameters, _ => [new IrReturn(null)]);
    return new IrCall(name, IrType.Void, arguments);
  }

  /// <summary><c>getNodeValue</c>: the characters of a text, a CDATA section, a comment or a processing instruction; <see langword="null"/> for any other kind.</summary>
  private string NodeValue() => this.Helper("java xml node value", IrType.Optional(IrType.String), [new IrLocal("node", IrXml.NodeType)], parameters => {
    var node = Local(parameters[0]);
    return [
      new IrIf(Binary(IrBinaryOp.LogicalOr, Equal(Kind(node), IrXml.Element), Binary(IrBinaryOp.Greater, Kind(node), Integer(IrXml.Comment))),
        Returning(new IrNone(IrType.Optional(IrType.String))), null),
      new IrReturn(new IrSome(IrXml.Of(IrIntrinsicOp.XmlValue, node)))
    ];
  });

  /// <summary>
  /// <c>getTextContent</c>: <see langword="null"/> for the document and its type; for an element the text
  /// and CDATA sections below it in document order, comments and processing instructions left out; for
  /// any other kind its characters.
  /// </summary>
  private string TextContent() => this.Helper("java xml text content", IrType.Optional(IrType.String), [new IrLocal("node", IrXml.NodeType)], parameters => {
    var node = Local(parameters[0]);
    return [
      new IrIf(Binary(IrBinaryOp.GreaterOrEqual, Kind(node), Integer(IrXml.DocumentNode)), Returning(new IrNone(IrType.Optional(IrType.String))), null),
      new IrIf(Equal(Kind(node), IrXml.Element), Returning(new IrSome(new IrCall(this.ElementText(), IrType.String, [node]))), null),
      new IrReturn(new IrSome(IrXml.Of(IrIntrinsicOp.XmlValue, node)))
    ];
  });

  /// <summary>The text of an element: its texts and CDATA sections, and those of the elements below it, in document order.</summary>
  private string ElementText() => this.Helper("java xml element text", IrType.String, [new IrLocal("node", IrXml.NodeType)], parameters => {
    var node = Local(parameters[0]);
    var (text, index, child) = (new IrLocal("text", IrType.String), new IrLocal("index", IrType.I32), new IrLocal("child", IrXml.NodeType));
    IrStmt Append(IrExpr part) => new IrAssign(text, Concat(Local(text), part));
    var characters = Binary(IrBinaryOp.LogicalOr, Equal(Kind(Local(child)), IrXml.Text), Equal(Kind(Local(child)), IrXml.CData));
    return [
      new IrDeclare(text, new IrStrConst("")),
      .. Counting(index, IrXml.Of(IrIntrinsicOp.XmlChildCount, node),
        new IrDeclare(child, IrXml.Of(IrIntrinsicOp.XmlChild, node, Local(index))),
        new IrIf(Equal(Kind(Local(child)), IrXml.Element), new IrBlock([Append(new IrCall(this.ElementText(), IrType.String, [Local(child)]))]),
          new IrBlock([new IrIf(characters, new IrBlock([Append(IrXml.Of(IrIntrinsicOp.XmlValue, Local(child)))]), null)]))),
      new IrReturn(Local(text))
    ];
  });

  /// <summary><c>getChildNodes</c>: the children in document order.</summary>
  private IrCall ChildNodes(IrExpr of, KNode at) => new(this.Helper("java xml child nodes", this.NodeListType(at), [new IrLocal("node", IrXml.NodeType)], parameters => {
    var node = Local(parameters[0]);
    var (list, index) = (new IrLocal("list", Nodes), new IrLocal("index", IrType.I32));
    return [
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, Nodes, [])),
      .. Counting(index, IrXml.Of(IrIntrinsicOp.XmlChildCount, node),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(list), IrXml.Of(IrIntrinsicOp.XmlChild, node, Local(index))]))),
      new IrReturn(this.NewNodeList(Local(list), new IrSome(node)))
    ];
  }), this.NodeListType(at), [of]);

  /// <summary>
  /// <c>==</c> and <c>===</c> of two <c>NodeList</c>s, which are the same where the JDK gives one object: the children of one node, and
  /// those of any two texts, CDATA sections, comments or processing instructions, which share one empty list; each
  /// <c>getElementsByTagName</c> gives a new one.
  /// </summary>
  private IrCall NodeListEquals(IrExpr left, IrExpr right) => new(this.Helper("java xml node list equals", IrType.Bool, [new IrLocal("a", left.Type), new IrLocal("b", left.Type)], parameters => {
    var (a, b) = (Local(parameters[0]), Local(parameters[1]));
    IrExpr OwnerOf(IrExpr list) => new IrFieldLoad(list, this._nodeList!.Fields[1]);
    IrExpr Owner(IrExpr list) => new IrUnwrap(OwnerOf(list)) { IsTested = true };
    IrExpr IsLeaf(IrExpr node) => new IrCall(this.KindAmong("leaf", [IrXml.Text, IrXml.CData, IrXml.Comment, IrXml.ProcessingInstruction]), IrType.Bool, [node]);
    return [
      new IrIf(new IrReferenceEquals(a, b), Returning(True), null),
      new IrIf(Binary(IrBinaryOp.LogicalOr, new IrIsNone(OwnerOf(a)), new IrIsNone(OwnerOf(b))), Returning(new IrConst(IrType.Bool, 0)), null),
      new IrReturn(Binary(IrBinaryOp.LogicalOr, new IrReferenceEquals(Owner(a), Owner(b)), Binary(IrBinaryOp.LogicalAnd, IsLeaf(Owner(a)), IsLeaf(Owner(b)))))
    ];
  }), IrType.Bool, [left, right]);

  /// <summary><c>NodeList.item</c>: the node at an index, <see langword="null"/> outside the list.</summary>
  private string NodeItem() => this.Helper("java xml item", IrType.Optional(IrXml.NodeType), [new IrLocal("list", Nodes), new IrLocal("index", IrType.I32)], parameters => {
    var (list, index) = (Local(parameters[0]), Local(parameters[1]));
    return [
      new IrIf(Outside(list, index), Returning(new IrNone(IrType.Optional(IrXml.NodeType))), null),
      new IrReturn(new IrSome(Get(list, index)))
    ];
  });

  /// <summary><c>getElementsByTagName</c>: the elements below a node of a name, or of any for <c>*</c>, in document order, the node itself left out.</summary>
  private IrCall ElementsByTagName(IrExpr below, IrExpr named, KNode at) => new(this.Helper("java xml elements by tag name", this.NodeListType(at), [new IrLocal("node", IrXml.NodeType), new IrLocal("name", IrType.String)], parameters => {
    var list = new IrLocal("list", Nodes);
    return [
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, Nodes, [])),
      new IrExprStmt(new IrCall(this.CollectElements(), IrType.Void, [Local(parameters[0]), Local(parameters[1]), Local(list)])),
      new IrReturn(this.NewNodeList(Local(list), new IrNone(IrType.Optional(IrXml.NodeType))))
    ];
  }), this.NodeListType(at), [below, named]);

  /// <summary>The elements below a node of a name, or of any for <c>*</c>, added to a list in document order.</summary>
  private string CollectElements() => this.Helper("java xml collect elements", IrType.Void,
    [new IrLocal("node", IrXml.NodeType), new IrLocal("name", IrType.String), new IrLocal("list", Nodes)], parameters => {
      var (node, name, list) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]));
      var (index, child) = (new IrLocal("index", IrType.I32), new IrLocal("child", IrXml.NodeType));
      var matches = Binary(IrBinaryOp.LogicalOr, SameText(name, new IrStrConst("*")), SameText(IrXml.Of(IrIntrinsicOp.XmlName, Local(child)), name));
      return [
        .. Counting(index, IrXml.Of(IrIntrinsicOp.XmlChildCount, node),
          new IrDeclare(child, IrXml.Of(IrIntrinsicOp.XmlChild, node, Local(index))),
          new IrIf(Equal(Kind(Local(child)), IrXml.Element), new IrBlock([
            new IrIf(matches, new IrBlock([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [list, Local(child)]))]), null),
            new IrExprStmt(new IrCall(this.CollectElements(), IrType.Void, [Local(child), name, list]))
          ]), null)),
        new IrReturn(null)
      ];
    });

  /// <summary><c>getAttribute</c>: the value of the attribute of a name; empty where the element has none of it.</summary>
  private string AttributeValue() => this.Helper("java xml attribute", IrType.String, [new IrLocal("node", IrXml.NodeType), new IrLocal("name", IrType.String)], parameters => {
    var (node, name) = (Local(parameters[0]), Local(parameters[1]));
    var index = new IrLocal("index", IrType.I32);
    return [
      .. Counting(index, IrXml.Of(IrIntrinsicOp.XmlAttributeCount, node),
        new IrIf(SameText(IrXml.Of(IrIntrinsicOp.XmlAttributeName, node, Local(index)), name), Returning(IrXml.Of(IrIntrinsicOp.XmlAttributeValue, node, Local(index))), null)),
      new IrReturn(new IrStrConst(""))
    ];
  });

  /// <summary><c>hasAttribute</c>: whether the element has the attribute of a name, written or a default of the DTD.</summary>
  private string AttributePresent() => this.Helper("java xml has attribute", IrType.Bool, [new IrLocal("node", IrXml.NodeType), new IrLocal("name", IrType.String)], parameters => {
    var (node, name) = (Local(parameters[0]), Local(parameters[1]));
    var index = new IrLocal("index", IrType.I32);
    return [
      .. Counting(index, IrXml.Of(IrIntrinsicOp.XmlAttributeCount, node),
        new IrIf(SameText(IrXml.Of(IrIntrinsicOp.XmlAttributeName, node, Local(index)), name), Returning(True), null)),
      new IrReturn(False)
    ];
  });

  /// <summary><c>getOwnerDocument</c>: the document node above a node; <see langword="null"/> for the document node itself.</summary>
  private string OwnerDocument() => this.Helper("java xml owner document", IrType.Optional(IrXml.NodeType), [new IrLocal("node", IrXml.NodeType)], parameters => {
    var optional = IrType.Optional(IrXml.NodeType);
    var (top, up) = (new IrLocal("top", IrXml.NodeType), new IrLocal("up", optional));
    return [
      new IrIf(Equal(Kind(Local(parameters[0])), IrXml.DocumentNode), Returning(new IrNone(optional)), null),
      new IrDeclare(top, Local(parameters[0])),
      new IrDeclare(up, IrXml.Of(IrIntrinsicOp.XmlParent, Local(top))),
      new IrWhile(Not(new IrIsNone(Local(up))), new IrBlock([
        new IrAssign(top, new IrUnwrap(Local(up)) { IsTested = true }),
        new IrAssign(up, IrXml.Of(IrIntrinsicOp.XmlParent, Local(top)))
      ])),
      new IrReturn(new IrSome(Local(top)))
    ];
  });

  /// <summary><c>getDocumentElement</c> and <c>getDoctype</c>: the first child of a kind; <see langword="null"/> where there is none.</summary>
  private string FirstOfKind(int kind) => this.Helper("java xml first of kind " + kind, IrType.Optional(IrXml.NodeType), [new IrLocal("node", IrXml.NodeType)], parameters => {
    var node = Local(parameters[0]);
    var index = new IrLocal("index", IrType.I32);
    var child = IrXml.Of(IrIntrinsicOp.XmlChild, node, Local(index));
    return [
      .. Counting(index, IrXml.Of(IrIntrinsicOp.XmlChildCount, node),
        new IrIf(Equal(Kind(child), kind), Returning(new IrSome(child)), null)),
      new IrReturn(new IrNone(IrType.Optional(IrXml.NodeType)))
    ];
  });

  /// <summary><c>getFirstChild</c> or <c>getLastChild</c>; <see langword="null"/> for a node without children.</summary>
  private string EndChild(bool first) => this.Helper(first ? "java xml first child" : "java xml last child", IrType.Optional(IrXml.NodeType), [new IrLocal("node", IrXml.NodeType)], parameters => {
    var node = Local(parameters[0]);
    var count = IrXml.Of(IrIntrinsicOp.XmlChildCount, node);
    return [
      new IrIf(Equal(count, 0), Returning(new IrNone(IrType.Optional(IrXml.NodeType))), null),
      new IrReturn(new IrSome(IrXml.Of(IrIntrinsicOp.XmlChild, node, first ? Integer(0) : Binary(IrBinaryOp.Subtract, count, Integer(1)))))
    ];
  });

  /// <summary><c>getNextSibling</c> or <c>getPreviousSibling</c>: the child of the parent a step away; <see langword="null"/> at either end and for the document node.</summary>
  private string Sibling(int step) => this.Helper(step > 0 ? "java xml next sibling" : "java xml previous sibling", IrType.Optional(IrXml.NodeType), [new IrLocal("node", IrXml.NodeType)], parameters => {
    var optional = IrType.Optional(IrXml.NodeType);
    var (up, parent, index, other) = (new IrLocal("up", optional), new IrLocal("parent", IrXml.NodeType), new IrLocal("index", IrType.I32), new IrLocal("other", IrType.I32));
    var count = IrXml.Of(IrIntrinsicOp.XmlChildCount, Local(parent));
    var inside = Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.GreaterOrEqual, Local(other), Integer(0)), Binary(IrBinaryOp.Less, Local(other), count));
    return [
      new IrDeclare(up, IrXml.Of(IrIntrinsicOp.XmlParent, Local(parameters[0]))),
      new IrIf(new IrIsNone(Local(up)), Returning(new IrNone(optional)), null),
      new IrDeclare(parent, new IrUnwrap(Local(up)) { IsTested = true }),
      new IrDeclare(other, Integer(0)),
      .. Counting(index, count,
        new IrIf(new IrReferenceEquals(IrXml.Of(IrIntrinsicOp.XmlChild, Local(parent), Local(index)), Local(parameters[0])), new IrBlock([
          new IrAssign(other, Binary(IrBinaryOp.Add, Local(index), Integer(step))),
          new IrIf(inside, Returning(new IrSome(IrXml.Of(IrIntrinsicOp.XmlChild, Local(parent), Local(other)))), null),
          new IrReturn(new IrNone(optional))
        ]), null)),
      new IrReturn(new IrNone(optional))
    ];
  });

  #endregion

}
