using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The probes a file runs on the host it finds itself in, decided as node decides them before the file is bound (#2687).
/// <list type="bullet">
/// <item><c>typeof globalThis</c> and <c>typeof global</c> are <c>'object'</c>, and <c>typeof window</c> and <c>typeof self</c> are <c>'undefined'</c>.</item>
/// <item>The global object and its Web Crypto object, <c>globalThis.crypto</c> or <c>crypto</c>, are truthy, and <c>typeof</c> of their <c>getRandomValues</c> is <c>'function'</c>.</item>
/// <item>A comparison of two strings, a negation, <c>&amp;&amp;</c>, <c>||</c>, <c>??</c>, <c>?:</c> and <c>if</c> fold where those decide them.</item>
/// <item>A <c>const</c> that holds the global object or its crypto object names it: each read is that object, and the declaration goes.</item>
/// </list>
/// So <c>const root = typeof globalThis !== 'undefined' ? globalThis : global</c> and the test of <c>root.crypto.getRandomValues</c>
/// that follows leave the call <c>globalThis.crypto.getRandomValues(bytes)</c> and the branch node takes. A file that declares
/// one of these names keeps what it says of it.
/// </summary>
internal sealed class HostProbes : PositionedRewriter {

  private static readonly HashSet<string> _globals = ["globalThis", "global"];
  private static readonly HashSet<string> _absent = ["window", "self"];

  private readonly HashSet<string> _declared;
  private readonly Dictionary<string, Expression> _aliases = [];

  private HostProbes(HashSet<string> declared) => this._declared = declared;

  /// <summary>The program with the probes of the host decided.</summary>
  /// <param name="program">The parsed file.</param>
  /// <returns>The program, rewritten where it probes the host.</returns>
  public static Program Rewrite(Program program) {
    var declared = Declared(program);
    // A file that probes nothing it does not declare itself is the file as it is.
    return Probes(program, declared) ? (Program)new HostProbes(declared).Visit(program)! : program;
  }

  /// <summary>Whether a node is the global object or its crypto object, which are objects and so truthy.</summary>
  private bool IsHost(Node node) => this.IsGlobal(node) || this.IsCrypto(node);

  private bool IsGlobal(Node node) => node is Identifier { Name: var name } && _globals.Contains(name) && !this._declared.Contains(name);

  private bool IsCrypto(Node node) => node switch {
    Identifier { Name: "crypto" } => !this._declared.Contains("crypto"),
    MemberExpression { Computed: false, Optional: false, Property: Identifier { Name: "crypto" } } member => this.IsGlobal(member.Object),
    _ => false
  };

  /// <summary>What a test is when the host decides it, or <see langword="null"/>.</summary>
  private bool? Truth(Node node) => node switch {
    BooleanLiteral literal => literal.Value,
    _ when this.IsHost(node) => true,
    _ => null
  };

  protected override object? VisitIdentifier(Identifier node)
    => this._aliases.TryGetValue(node.Name, out var named) ? Copy(named, node) : node;

  protected override object? VisitMemberExpression(MemberExpression node) {
    // The name of a property is no read of a variable.
    var target = (Expression)this.Visit(node.Object)!;
    var property = node.Computed ? (Expression)this.Visit(node.Property)! : node.Property;
    return node.UpdateWith(target, property);
  }

  protected override object? VisitObjectProperty(ObjectProperty node) {
    var key = node.Computed ? (Expression)this.Visit(node.Key)! : node.Key;
    return node.UpdateWith(key, (Node)this.Visit(node.Value)!);
  }

  protected override object? VisitUnaryExpression(UnaryExpression node) {
    var visited = (UnaryExpression)base.VisitUnaryExpression(node)!;
    if (visited.Operator == Operator.LogicalNot && this.Truth(visited.Argument) is { } truth)
      return Boolean(!truth, visited);

    if (visited.Operator != Operator.TypeOf)
      return visited;

    var kind = visited.Argument switch {
      _ when this.IsHost(visited.Argument) => "object",
      Identifier { Name: var name } when _absent.Contains(name) && !this._declared.Contains(name) => "undefined",
      MemberExpression { Computed: false, Property: Identifier { Name: "getRandomValues" } } member when this.IsCrypto(member.Object) => "function",
      _ => null
    };
    return kind is null ? visited : new StringLiteral(kind, $"'{kind}'") { Range = visited.Range, Location = visited.Location };
  }

  protected override object? VisitBinaryExpression(BinaryExpression node) {
    var visited = (BinaryExpression)base.VisitBinaryExpression(node)!;
    if (visited is LogicalExpression logical)
      return this.Logical(logical);

    if (visited is not { Left: StringLiteral left, Right: StringLiteral right })
      return visited;

    return visited.Operator switch {
      Operator.StrictEquality or Operator.Equality => Boolean(left.Value == right.Value, visited),
      Operator.StrictInequality or Operator.Inequality => Boolean(left.Value != right.Value, visited),
      _ => visited
    };
  }

  private Expression Logical(LogicalExpression visited) {
    if (this.Truth(visited.Left) is not { } truth)
      return visited;

    // Neither the host's objects nor a boolean are null or undefined: a ?? keeps its left.
    return visited.Operator switch {
      Operator.LogicalAnd => truth ? visited.Right : visited.Left,
      Operator.LogicalOr => truth ? visited.Left : visited.Right,
      _ => visited.Left
    };
  }

  protected override object? VisitConditionalExpression(ConditionalExpression node) {
    var visited = (ConditionalExpression)base.VisitConditionalExpression(node)!;
    return this.Truth(visited.Test) is { } truth ? truth ? visited.Consequent : visited.Alternate : visited;
  }

  protected override object? VisitIfStatement(IfStatement node) {
    var visited = (IfStatement)base.VisitIfStatement(node)!;
    return this.Truth(visited.Test) is { } truth
      ? truth ? visited.Consequent : visited.Alternate ?? new EmptyStatement { Range = visited.Range, Location = visited.Location }
      : visited;
  }

  protected override object? VisitBlockStatement(BlockStatement node)
    => this.Statements(node.Body) is { } statements ? ((NestedBlockStatement)node).UpdateWith(statements) : node;

  protected override object? VisitFunctionBody(FunctionBody node)
    => this.Statements(node.Body) is { } statements ? node.UpdateWith(statements) : node;

  /// <summary>The statements of a block with the probes decided, or <see langword="null"/> where none changes.</summary>
  private NodeList<Statement>? Statements(NodeList<Statement> body) {
    var statements = new List<Statement>();
    var named = new List<string>();
    for (var index = 0; index < body.Count; ++index) {
      var statement = (Statement)this.Visit(body[index])!;
      // A constant of the host is a name of it: the reads after it are the object, where nothing after it declares the name again.
      if (statement is VariableDeclaration { Kind: VariableDeclarationKind.Const, Declarations: [{ Id: Identifier { Name: var name }, Init: { } value }] }
          && this.IsHost(value) && !body.Skip(index + 1).Any(rest => Declares(rest, name))) {
        this._aliases[name] = value;
        named.Add(name);
        continue;
      }

      statements.Add(statement);
    }

    foreach (var name in named)
      this._aliases.Remove(name);

    return named.Count == 0 && statements.SequenceEqual(body) ? null : NodeList.From(statements);
  }

  private static BooleanLiteral Boolean(bool value, Node at) => new(value, value ? "true" : "false") { Range = at.Range, Location = at.Location };

  /// <summary>A copy of the global object or its crypto object at the place of a read.</summary>
  private static Expression Copy(Expression host, Node at) => host is Identifier name
    ? new Identifier(name.Name) { Range = at.Range, Location = at.Location }
    : new MemberExpression(Copy(((MemberExpression)host).Object, at), Copy(((MemberExpression)host).Property, at), false, false) { Range = at.Range, Location = at.Location };

  /// <summary>Whether the file names a host object or a host probe it does not declare itself, which leaves nothing to decide otherwise.</summary>
  private static bool Probes(Node root, HashSet<string> declared) {
    var pending = new Stack<Node>([root]);
    while (pending.TryPop(out var node)) {
      if (node is Identifier { Name: var name } && (_globals.Contains(name) || _absent.Contains(name) || name == "crypto") && !declared.Contains(name))
        return true;

      foreach (var child in node.ChildNodes)
        pending.Push(child);
    }

    return false;
  }

  /// <summary>Every name the file declares: a variable, a function, a class or a parameter.</summary>
  private static HashSet<string> Declared(Node root) {
    var names = new HashSet<string>(System.StringComparer.Ordinal);
    var pending = new Stack<Node>([root]);
    while (pending.TryPop(out var node)) {
      foreach (var name in NamesOf(node))
        names.Add(name);

      foreach (var child in node.ChildNodes)
        pending.Push(child);
    }

    return names;
  }

  /// <summary>Whether a statement, or anything inside it, declares a name.</summary>
  private static bool Declares(Node root, string name) {
    var pending = new Stack<Node>([root]);
    while (pending.TryPop(out var node)) {
      if (NamesOf(node).Contains(name))
        return true;

      foreach (var child in node.ChildNodes)
        pending.Push(child);
    }

    return false;
  }

  /// <summary>The names a node declares itself.</summary>
  private static IEnumerable<string> NamesOf(Node node) {
    if (node is VariableDeclarator { Id: Identifier variable })
      yield return variable.Name;
    if (node is FunctionDeclaration { Id: { } function })
      yield return function.Name;
    if (node is ClassDeclaration { Id: { } type })
      yield return type.Name;
    if (node is IFunction declared)
      foreach (var parameter in declared.Params.OfType<Identifier>())
        yield return parameter.Name;
    if (node is CatchClause { Param: Identifier caught })
      yield return caught.Name;
  }
}
