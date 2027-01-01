using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The stores to the <c>name</c> and the <c>length</c> of a class or a function of the file that nothing reads (#2822). Neither
/// property is writable (ECMA-262 §10.2.9, §10.2.10), so such a store throws a TypeError in strict code (§6.2.5.6 PutValue) - every
/// module, every class body, what follows <c>'use strict'</c> - and does nothing in a sloppy script, its value evaluated all the same.
/// <para>A class that declares a static member of the name has a property of its own there, and one the file defines the property of
/// may have a writable one; those, a name the file declares twice or assigns, and a property the file reads stay as they are.</para>
/// </summary>
internal sealed class ReadOnlyNames : PositionedRewriter {

  private readonly string _source;

  /// <summary>The classes and functions, by name.</summary>
  private readonly Dictionary<string, Node> _owners;

  /// <summary>The properties the file reads of them.</summary>
  private readonly HashSet<(string Owner, string Key)> _kept;

  private bool _strict;

  private int _depth;

  private ReadOnlyNames(string source, bool strict, Dictionary<string, Node> owners, HashSet<(string Owner, string Key)> kept)
    => (this._source, this._strict, this._owners, this._kept) = (source, strict, owners, kept);

  /// <summary>The program with each such store replaced by what it does.</summary>
  /// <param name="program">The parsed file.</param>
  /// <param name="source">Its text, which node's message quotes.</param>
  /// <returns>The program, rewritten where it holds such a store.</returns>
  public static Program Rewrite(Program program, string source) {
    var nodes = new List<(Node Node, Node? Parent)>();
    var pending = new Stack<(Node Node, Node? Parent)>([(program, null)]);
    while (pending.TryPop(out var visit)) {
      nodes.Add(visit);
      foreach (var child in visit.Node.ChildNodes)
        pending.Push((child, visit.Node));
    }

    var stores = nodes.Where(visit => visit.Node is ExpressionStatement && Store(visit.Node) is not null).Select(visit => (AssignmentExpression)((ExpressionStatement)visit.Node).Expression).ToList();
    if (stores.Count == 0)
      return program;

    var owners = new Dictionary<string, Node>(System.StringComparer.Ordinal);
    foreach (var statement in program.Body)
      if ((statement is ExportNamedDeclaration { Declaration: { } exported } ? exported : statement is ExportDefaultDeclaration { Declaration: var given } ? given : statement) is var declaration
          && (declaration switch { ClassDeclaration { Id: { } id } => id, FunctionDeclaration { Id: { } id } => id, _ => null }) is { } named)
        owners.TryAdd(named.Name, declaration);

    // A name that stands for anything else somewhere - a second declaration, a parameter, a target of an assignment - is left alone.
    foreach (var (node, parent) in nodes)
      if (node is Identifier { Name: var name } && owners.TryGetValue(name, out var owner) && parent != owner && Binds(node, parent))
        owners.Remove(name);

    var kept = new HashSet<(string, string)>();
    foreach (var (node, _) in nodes)
      switch (node) {
        case MemberExpression { Object: Identifier { Name: var name } } member when KeyOf(member) is { } key && !stores.Exists(store => store.Left == member):
          kept.Add((name, key));
          break;
        case CallExpression { Callee: MemberExpression { Object: Identifier { Name: "Object" or "Reflect" } }, Arguments: [Identifier { Name: var defined }, ..] }:
          kept.Add((defined, "name"));
          kept.Add((defined, "length"));
          break;
      }

    foreach (var (name, declaration) in owners)
      if (declaration is ClassDeclaration { Body: var body })
        foreach (var member in body.Body)
          if (member is MethodDefinition { Static: true } or PropertyDefinition { Static: true } or AccessorProperty { Static: true })
            kept.Add((name, member.ChildNodes.First() switch { Identifier { Name: var spelled } => spelled, StringLiteral { Value: var text } => text, _ => "" }));

    return (Program)new ReadOnlyNames(source, program.Strict, owners, kept).Visit(program)!;
  }

  /// <summary>The key of a member expression that is the name or the length of its object, or <see langword="null"/>.</summary>
  private static string? KeyOf(MemberExpression member)
    => (member.Computed ? (member.Property as StringLiteral)?.Value : (member.Property as Identifier)?.Name) is ("name" or "length") and var key ? key : null;

  /// <summary>The object and the key a statement stores the name or the length of, or <see langword="null"/>.</summary>
  private static (string Owner, string Key)? Store(Node statement)
    => statement is ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Object: Identifier { Name: var owner } } target } } && KeyOf(target) is { } key ? (owner, key) : null;

  /// <summary>Whether an identifier declares a variable or is assigned.</summary>
  private static bool Binds(Node name, Node? parent) => parent switch {
    VariableDeclarator declarator => declarator.Id == name,
    AssignmentExpression assignment => assignment.Left == name,
    AssignmentPattern pattern => pattern.Left == name,
    UpdateExpression or RestElement or ArrayPattern or CatchClause => true,
    IFunction function => function.Id == name || function.Params.Any(parameter => parameter == name),
    IClass type => type.Id == name,
    AssignmentProperty property => property.Value == name,
    ImportSpecifier or ImportDefaultSpecifier or ImportNamespaceSpecifier => true,
    ForInStatement loop => loop.Left == name,
    ForOfStatement loop => loop.Left == name,
    _ => false
  };

  protected override object? VisitFunctionBody(FunctionBody node) {
    var outer = this._strict;
    this._strict |= node.Strict;
    ++this._depth;
    var visited = (FunctionBody)base.VisitFunctionBody(node)!;
    --this._depth;
    this._strict = outer;
    return Ended(visited.Body) is { } statements ? visited.UpdateWith(statements) : visited;
  }

  protected override object? VisitClassBody(ClassBody node) {
    var outer = this._strict;
    this._strict = true;
    var visited = base.VisitClassBody(node);
    this._strict = outer;
    return visited;
  }

  protected override object? VisitBlockStatement(BlockStatement node) {
    var visited = (BlockStatement)base.VisitBlockStatement(node)!;
    return this._depth > 0 && visited is NestedBlockStatement nested && Ended(nested.Body) is { } statements ? nested.UpdateWith(statements) : visited;
  }

  protected override object? VisitExpressionStatement(ExpressionStatement node) {
    var visited = (ExpressionStatement)base.VisitExpressionStatement(node)!;
    if (Store(node) is not { } store || !this._owners.TryGetValue(store.Owner, out var owner) || this._kept.Contains(store))
      return visited;

    var value = ((AssignmentExpression)visited.Expression).Right;
    var (range, location) = (node.Range, node.Location);
    var idle = value is Literal or Identifier or ThisExpression or FunctionExpression or ArrowFunctionExpression;
    if (!this._strict)
      return idle ? new EmptyStatement { Range = range, Location = location } : new NonSpecialExpressionStatement(value) { Range = range, Location = location };

    var message = $"Cannot assign to read only property '{store.Key}' of function '{this._source[owner.Start..owner.End]}'";
    var error = new NewExpression(new Identifier("TypeError") { Range = range, Location = location },
      NodeList.From<Expression>([new StringLiteral(message, "''") { Range = range, Location = location }])) { Range = range, Location = location };
    var thrown = new ThrowStatement(error) { Range = range, Location = location };
    this._thrown.Add(thrown);
    if (idle)
      return thrown;

    var both = new NestedBlockStatement(NodeList.From<Statement>([new NonSpecialExpressionStatement(value) { Range = value.Range, Location = value.Location }, thrown])) { Range = range, Location = location };
    this._thrown.Add(both);
    return both;
  }

  private readonly HashSet<Statement> _thrown = [];

  /// <summary>The statements of a block up to the first such store, with the functions and <c>var</c> names declared behind it; <see langword="null"/> where none throws.</summary>
  private NodeList<Statement>? Ended(NodeList<Statement> body) {
    for (var index = 0; index < body.Count - 1; ++index)
      if (this._thrown.Contains(body[index]))
        return NodeList.From([.. body.Take(index), .. body.Skip(index + 1).Where(statement => statement is FunctionDeclaration), .. body.Skip(index + 1).SelectMany(UndefinedGlobals.Vars), body[index]]);

    return null;
  }

}
