using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// The names the <c>var</c> declarations of one function declare (#3685). A var is one variable of the whole function
/// (ECMA-262 §10.2.11), so none of these names is one of the module anywhere in the function, and a name a
/// <c>for (var …)</c> header declares that is read outside such loops is one variable all of them share.
/// </summary>
internal sealed class VarNames {

  /// <summary>The names of a function without a body of statements.</summary>
  public static readonly VarNames None = new();

  /// <summary>Every name a var of the function declares, wherever it stands.</summary>
  private readonly HashSet<string> _declared = [];

  /// <summary>The names something outside the loops that declare them reads or writes.</summary>
  private readonly HashSet<string> _used = [];

  /// <summary>The names each <c>for (var …)</c> header of plain names declares.</summary>
  private readonly List<List<string>> _headers = [];

  /// <summary>Reads the names of a function; the functions and classes nested in it have their own.</summary>
  public static VarNames Of(Node body) {
    var names = new VarNames();
    names.Visit(body, []);

    // The names of one header are declared together, so that one that outlives its loop takes the others along.
    names._used.IntersectWith(names._headers.SelectMany(header => header));
    while (names._headers.Exists(header => names._used.Overlaps(header) && !names._used.IsSupersetOf(header)))
      foreach (var header in names._headers.Where(header => names._used.Overlaps(header)))
        names._used.UnionWith(header);

    return names;
  }

  /// <summary>Whether a var of the function declares a name.</summary>
  public bool Declares(string name) => this._declared.Contains(name);

  /// <summary>Whether the variables of a <c>for</c> header are used after their loop: a header of <c>var</c> with plain names only.</summary>
  public bool Outlive(ForStatement loop) => Header(loop) is { } header && this._used.Overlaps(header);

  /// <summary>The names a header of <c>var</c> declares, or <see langword="null"/> for any other header or one with a pattern.</summary>
  private static List<string>? Header(ForStatement loop)
    => loop.Init is VariableDeclaration { Kind: VariableDeclarationKind.Var } header && header.Declarations.All(declarator => declarator.Id is Identifier)
      ? [.. header.Declarations.Select(declarator => ((Identifier)declarator.Id).Name)] : null;

  /// <summary>Visits a node; a name in <paramref name="own"/> is the variable of a loop or of a block around the node.</summary>
  private void Visit(Node node, HashSet<string> own) {
    switch (node) {
      case Identifier { Name: var name }:
        if (!own.Contains(name))
          this._used.Add(name);

        break;
      case IFunction or IClass:
        break;
      case MemberExpression { Computed: false } member:
        this.Visit(member.Object, own);
        break;
      case Property { Computed: false } property:
        this.Visit(property.Value, own);
        break;
      case LabeledStatement labelled:
        this.Visit(labelled.Body, own);
        break;
      case BreakStatement or ContinueStatement:
        break;
      case VariableDeclaration declaration:
        // The initializer is read before the name has its value.
        foreach (var declarator in declaration.Declarations) {
          if (declaration.Kind == VariableDeclarationKind.Var)
            this._declared.UnionWith(Bound(declarator.Id));

          if (declarator.Init is not null)
            this.Visit(declarator.Init, own);
        }

        break;
      case ForStatement loop:
        if (Header(loop) is { } names)
          this._headers.Add(names);

        if (loop.Init is not null)
          this.Visit(loop.Init, own);

        this.VisitAll([loop.Test, loop.Update, loop.Body], With(own, loop.Init));
        break;
      case ForOfStatement each:
        this.VisitAll([each.Left, each.Body], With(own, each.Left));
        this.Visit(each.Right, own);
        break;
      case ForInStatement each:
        this.VisitAll([each.Left, each.Body], With(own, each.Left));
        this.Visit(each.Right, own);
        break;
      case CatchClause caught:
        this.Visit(caught.Body, caught.Param is null ? own : [.. own, .. Bound(caught.Param)]);
        break;
      case BlockStatement block:
        this.VisitAll(block.Body, Block(own, block.Body));
        break;
      case SwitchStatement choice:
        this.Visit(choice.Discriminant, own);
        var inside = Block(own, choice.Cases.SelectMany(section => section.Consequent));
        foreach (var section in choice.Cases)
          this.VisitAll([section.Test, .. section.Consequent], inside);

        break;
      default:
        this.VisitAll(node.ChildNodes, own);
        break;
    }
  }

  private void VisitAll(IEnumerable<Node?> nodes, HashSet<string> own) {
    foreach (var node in nodes)
      if (node is not null)
        this.Visit(node, own);
  }

  /// <summary>The names of a block with those its own <c>let</c>, <c>const</c> and functions declare.</summary>
  private static HashSet<string> Block(HashSet<string> own, IEnumerable<Statement> statements)
    => [.. own, .. statements.SelectMany(statement => statement switch {
      VariableDeclaration { Kind: not VariableDeclarationKind.Var } declaration => Bound(declaration),
      FunctionDeclaration { Id: { } id } => [id.Name],
      _ => []
    })];

  /// <summary>The names around a loop with those its header declares.</summary>
  private static HashSet<string> With(HashSet<string> own, Node? header) => header is VariableDeclaration declaration ? [.. own, .. Bound(declaration)] : own;

  private static IEnumerable<string> Bound(VariableDeclaration declaration) => declaration.Declarations.SelectMany(declarator => Bound(declarator.Id));

  /// <summary>The names a declared name or pattern binds.</summary>
  private static IEnumerable<string> Bound(Node pattern) => pattern switch {
    Identifier { Name: var name } => [name],
    AssignmentPattern { Left: var target } => Bound(target),
    Property property => Bound(property.Value),
    _ => pattern.ChildNodes.SelectMany(Bound)
  };

}
