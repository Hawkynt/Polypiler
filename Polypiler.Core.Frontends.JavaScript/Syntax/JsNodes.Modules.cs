using System.Collections.Generic;

namespace Polypiler.Core.Frontends.JavaScript.Syntax;

/// <summary>A statement that moves names between modules.</summary>
public abstract class ImportOrExportDeclaration : Statement {

  /// <summary>A module statement at the range.</summary>
  protected ImportOrExportDeclaration(Range range)
    : base(range) {
  }

}

/// <summary>The names a module takes in.</summary>
public sealed class ImportDeclaration : ImportOrExportDeclaration {

  /// <summary>An import at the range, reading from the source.</summary>
  public ImportDeclaration(IEnumerable<Node> specifiers, StringLiteral source, Range range)
    : base(range) {
    this.Specifiers = new NodeList<Node>(specifiers);
    this.Source = source;
    this.AddChildren(this.Specifiers);
    this.AddChild(source);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ImportDeclaration;

  /// <summary>The names, in order; empty for a bare side-effect import.</summary>
  public NodeList<Node> Specifiers { get; }

  /// <summary>The module read.</summary>
  public StringLiteral Source { get; }

}

/// <summary>One name of an import.</summary>
public abstract class ImportDeclarationSpecifier : Node {

  /// <summary>An imported name at the range, local under the name.</summary>
  protected ImportDeclarationSpecifier(Node local, Range range)
    : base(range) => this.Local = local;

  /// <summary>The name the module holds it under.</summary>
  public Node Local { get; }

}

/// <summary>One named import: the name in the module and the name it arrives under.</summary>
public sealed class ImportSpecifier : ImportDeclarationSpecifier {

  /// <summary>A named import at the range.</summary>
  public ImportSpecifier(Node imported, Node local, Range range)
    : base(local, range) {
    this.Imported = imported;
    this.AddChild(imported);
    if (!ReferenceEquals(imported, local))
      this.AddChild(local);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ImportSpecifier;

  /// <summary>The name in the module.</summary>
  public Node Imported { get; }

}

/// <summary>The default import.</summary>
public sealed class ImportDefaultSpecifier : ImportDeclarationSpecifier {

  /// <summary>A default import at the range.</summary>
  public ImportDefaultSpecifier(Node local, Range range)
    : base(local, range) => this.AddChild(local);

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ImportDefaultSpecifier;

}

/// <summary>The whole module gathered under one name.</summary>
public sealed class ImportNamespaceSpecifier : ImportDeclarationSpecifier {

  /// <summary>A namespace import at the range.</summary>
  public ImportNamespaceSpecifier(Node local, Range range)
    : base(local, range) => this.AddChild(local);

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ImportNamespaceSpecifier;

}

/// <summary>The names a module hands out.</summary>
public abstract class ExportDeclaration : ImportOrExportDeclaration {

  /// <summary>An export at the range.</summary>
  protected ExportDeclaration(Range range)
    : base(range) {
  }

}

/// <summary>A declaration or a list of names exported in place.</summary>
public sealed class ExportNamedDeclaration : ExportDeclaration {

  /// <summary>A named export at the range, with or without the declaration and the source.</summary>
  public ExportNamedDeclaration(Statement? declaration, IEnumerable<Node> specifiers, StringLiteral? source, Range range)
    : base(range) {
    this.Declaration = declaration;
    this.Specifiers = new NodeList<Node>(specifiers);
    this.Source = source;
    this.AddChild(declaration);
    this.AddChildren(this.Specifiers);
    this.AddChild(source);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ExportNamedDeclaration;

  /// <summary>The declaration carried by the export.</summary>
  public Statement? Declaration { get; }

  /// <summary>The names, in order.</summary>
  public NodeList<Node> Specifiers { get; }

  /// <summary>The module re-exported from.</summary>
  public StringLiteral? Source { get; }

}

/// <summary>The one value a module hands out as its default.</summary>
public sealed class ExportDefaultDeclaration : ExportDeclaration {

  /// <summary>A default export at the range.</summary>
  public ExportDefaultDeclaration(Node declaration, Range range)
    : base(range) {
    this.Declaration = declaration;
    this.AddChild(declaration);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ExportDefaultDeclaration;

  /// <summary>Where the word <c>default</c> stands, the place of a second default export's refusal.</summary>
  internal int DefaultAt { get; init; }

  /// <summary>The exported value or declaration.</summary>
  public Node Declaration { get; }

}

/// <summary>Everything one module exports, handed on.</summary>
public sealed class ExportAllDeclaration : ExportDeclaration {

  /// <summary>A star export at the range, under the name when there is one.</summary>
  public ExportAllDeclaration(Node? exported, StringLiteral source, Range range)
    : base(range) {
    this.Exported = exported;
    this.Source = source;
    this.AddChild(exported);
    this.AddChild(source);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ExportAllDeclaration;

  /// <summary>The name the whole module arrives under.</summary>
  public Node? Exported { get; }

  /// <summary>The module re-exported from.</summary>
  public StringLiteral Source { get; }

}

/// <summary>One name of an export.</summary>
public sealed class ExportSpecifier : Node {

  /// <summary>An exported name at the range.</summary>
  public ExportSpecifier(Node local, Node exported, Range range)
    : base(range) {
    this.Local = local;
    this.Exported = exported;
    this.AddChild(local);
    if (!ReferenceEquals(local, exported))
      this.AddChild(exported);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ExportSpecifier;

  /// <summary>The name in this module.</summary>
  public Node Local { get; }

  /// <summary>The name handed out.</summary>
  public Node Exported { get; }

}

/// <summary>A module loaded at run time.</summary>
public sealed class ImportExpression : Expression {

  /// <summary>A dynamic import at the range, with or without the options.</summary>
  public ImportExpression(Node source, Node? options, Range range)
    : base(range) {
    this.Source = source;
    this.Options = options;
    this.AddChild(source);
    this.AddChild(options);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.ImportExpression;

  /// <summary>The module asked for.</summary>
  public Node Source { get; }

  /// <summary>The options.</summary>
  public Node? Options { get; }

}

/// <summary>A property of the module itself: <c>import.meta</c>.</summary>
public sealed class MetaProperty : Expression {

  /// <summary>A meta property at the range.</summary>
  public MetaProperty(Identifier meta, Identifier property, Range range)
    : base(range) {
    this.Meta = meta;
    this.Property = property;
    this.AddChild(meta);
    this.AddChild(property);
  }

  /// <inheritdoc/>
  public override NodeType Type => NodeType.MetaProperty;

  /// <summary>The keyword part.</summary>
  public Identifier Meta { get; }

  /// <summary>The property.</summary>
  public Identifier Property { get; }

}
