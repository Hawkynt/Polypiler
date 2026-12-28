using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The tables of tuples of a file, rows of mixed kinds read at fixed positions, as objects of a class of their own (#2847). Where
/// <c>const fields = [['the challenge', lay.chall3], ['the IV seed', lay.ivPre + 7]]</c> holds Arrays of one length
/// whose positions hold a string here and something else there, and the file reads it only as
/// <c>for (const f of fields)</c> with <c>f[0]</c> and <c>f[1]</c>, as <c>fields[i][1]</c> or as <c>fields.length</c>, every row is
/// <c>new FieldsRow('the challenge', lay.chall3)</c> of a class <c>FieldsRow</c> whose constructor keeps its arguments as
/// <c>item0</c>, <c>item1</c>, …, and every read of a position the read of its field, before the file is bound. Nothing else can see a
/// row: none is written, grown, handed on or read at a position that is not a constant, so the object holds what the Array would. A
/// table read in any other way stays an Array, and elements of two kinds are refused as before.
/// </summary>
internal sealed class Tuples : AstRewriter {

  private readonly Dictionary<ArrayExpression, string> _rows;
  private readonly HashSet<MemberExpression> _reads;

  private Tuples(Dictionary<ArrayExpression, string> rows, HashSet<MemberExpression> reads) => (this._rows, this._reads) = (rows, reads);

  /// <summary>The program with each table of tuples as a table of objects of a class made for it.</summary>
  /// <param name="program">The parsed file.</param>
  /// <returns>The program, rewritten where it holds such a table.</returns>
  public static Program Rewrite(Program program) {
    var (rows, reads, classes) = Find(program);
    if (rows.Count == 0)
      return program;

    var visited = (Program)new Tuples(rows, reads).Visit(program)!;
    return visited.UpdateWith(NodeList.From<Statement>([.. classes, .. visited.Body]));
  }

  /// <summary>The key a position of a row is: <c>item0</c>, <c>item1</c>, ….</summary>
  internal static string Key(int position) => "item" + position;

  protected override object? VisitArrayExpression(ArrayExpression node) {
    var visited = (ArrayExpression)base.VisitArrayExpression(node)!;
    if (!this._rows.TryGetValue(node, out var made))
      return visited;

    var arguments = NodeList.From(visited.Elements.Select(element => (Expression)element!));
    return new NewExpression(new Identifier(made) { Range = node.Range, Location = node.Location }, arguments) { Range = node.Range, Location = node.Location };
  }

  protected override object? VisitMemberExpression(MemberExpression node) {
    if (!this._reads.Contains(node))
      return base.VisitMemberExpression(node);

    var target = (Expression)this.Visit(node.Object)!;
    var position = (int)((NumericLiteral)node.Property).Value;
    return new MemberExpression(target, new Identifier(Key(position)) { Range = node.Property.Range, Location = node.Property.Location }, false, false) {
      Range = node.Range, Location = node.Location
    };
  }

  /// <summary>
  /// <c>class FieldsRow { constructor(item0, item1) { this.item0 = item0; this.item1 = item1; } }</c>, at the place of the first row
  /// so that no comment of the file documents it.
  /// </summary>
  private static ClassDeclaration Class(string name, int length, Node at) {
    var (range, location) = (at.Range, at.Location);
    Identifier Name(string text) => new(text) { Range = range, Location = location };
    var parameters = Enumerable.Range(0, length).Select(position => (Node)Name(Key(position))).ToList();
    var stores = Enumerable.Range(0, length).Select(position => (Statement)new NonSpecialExpressionStatement(new AssignmentExpression(Operator.Assignment,
      new MemberExpression(new ThisExpression() { Range = range, Location = location }, Name(Key(position)), false, false) { Range = range, Location = location },
      Name(Key(position))) { Range = range, Location = location }) { Range = range, Location = location }).ToList();
    var body = new FunctionBody(NodeList.From(stores), true) { Range = range, Location = location };
    var function = new FunctionExpression(null, NodeList.From(parameters), body, false, false) { Range = range, Location = location };
    var constructor = new MethodDefinition(PropertyKind.Constructor, Name("constructor"), function, false, false, NodeList.From<Decorator>([])) { Range = range, Location = location };
    return new ClassDeclaration(Name(name), null, new ClassBody(NodeList.From<Node>([constructor])) { Range = range, Location = location }, NodeList.From<Decorator>([])) {
      Range = range, Location = location
    };
  }

  /// <summary>An occurrence of a name with the nodes above it, nearest first.</summary>
  private sealed record Use(Identifier Name, Node? Parent, Node? Above, Node? Top);

  /// <summary>The rows to make records of and the reads of their positions, of every table every use of which allows it.</summary>
  private static (Dictionary<ArrayExpression, string> Rows, HashSet<MemberExpression> Reads, List<ClassDeclaration> Classes) Find(Program program) {
    var declarations = new Dictionary<string, int>(System.StringComparer.Ordinal);
    var tables = new List<(string Name, VariableDeclarator Declarator, List<ArrayExpression> Rows, int Length)>();
    var uses = new Dictionary<string, List<Use>>(System.StringComparer.Ordinal);
    Walk(program, null, null, null);

    var rows = new Dictionary<ArrayExpression, string>();
    var reads = new HashSet<MemberExpression>();
    var classes = new List<ClassDeclaration>();
    foreach (var (name, declarator, table, length) in tables) {
      if (declarations[name] != 1)
        continue;

      var found = new List<MemberExpression>();
      var fits = true;
      foreach (var use in uses.GetValueOrDefault(name) ?? []) {
        if (use.Parent == declarator)
          continue;

        if (use.Parent is MemberExpression { Computed: false, Property: Identifier { Name: "length" } } counted && counted.Object == use.Name && !IsWritten(counted, use.Above))
          continue;

        if (use.Parent is MemberExpression { Computed: true } row && row.Object == use.Name && Position(use.Above, row, length) is { } read && !IsWritten(read, use.Top)) {
          found.Add(read);
          continue;
        }

        if (use.Parent is ForOfStatement { Left: VariableDeclaration { Declarations: [{ Id: Identifier each }] } } loop && loop.Right == use.Name
            && declarations.GetValueOrDefault(each.Name) == 1 && RowReads(each.Name, length) is { } taken) {
          found.AddRange(taken);
          continue;
        }

        fits = false;
        break;
      }

      if (!fits)
        continue;

      // The class is named after the table, FieldsRow for fields, and after no name the file declares.
      var made = char.ToUpperInvariant(name[0]) + name[1..] + "Row";
      for (var suffix = 2; declarations.ContainsKey(made); ++suffix)
        made = char.ToUpperInvariant(name[0]) + name[1..] + "Row" + suffix;
      declarations[made] = 1;
      foreach (var row in table)
        rows[row] = made;
      reads.UnionWith(found);
      classes.Add(Class(made, length, table[0]));
    }

    return (rows, reads, classes);

    // The reads of the positions of the variable a loop takes each row into, or null where it is read in any other way.
    List<MemberExpression>? RowReads(string each, int length) {
      var taken = new List<MemberExpression>();
      foreach (var use in uses.GetValueOrDefault(each) ?? []) {
        if (use.Parent is VariableDeclarator { Id: var declared } && declared == use.Name)
          continue;

        if (Position(use.Parent, use.Name, length) is not { } read || IsWritten(read, use.Above))
          return null;

        taken.Add(read);
      }

      return taken;
    }

    void Walk(Node node, Node? parent, Node? above, Node? top) {
      foreach (var declared in NamesOf(node))
        declarations[declared] = declarations.GetValueOrDefault(declared) + 1;

      if (node is VariableDeclarator { Id: Identifier table, Init: ArrayExpression { Elements.Count: > 0 } literal } declarator
          && parent is VariableDeclaration { Kind: VariableDeclarationKind.Const } && Rows(literal) is { } made)
        tables.Add((table.Name, declarator, made, ((ArrayExpression)literal.Elements[0]!).Elements.Count));

      if (node is Identifier name && !IsKey(name, parent)) {
        if (!uses.TryGetValue(name.Name, out var list))
          uses[name.Name] = list = [];
        list.Add(new Use(name, parent, above, top));
      }

      foreach (var child in node.ChildNodes)
        Walk(child, node, parent, above);
    }
  }

  /// <summary>The rows of a table of tuples: Arrays of one length, two at least, without holes or spreads, a position of which holds a string and another never does.</summary>
  private static List<ArrayExpression>? Rows(ArrayExpression table) {
    if (table.Elements.Any(row => row is not ArrayExpression { Elements.Count: >= 2 } made || made.Elements.Any(element => element is null or SpreadElement)))
      return null;

    var rows = table.Elements.Cast<ArrayExpression>().ToList();
    var length = rows[0].Elements.Count;
    if (rows.Any(row => row.Elements.Count != length))
      return null;

    var strings = Enumerable.Range(0, length).Select(position => rows.Any(row => IsText(row.Elements[position]!))).ToList();
    var others = Enumerable.Range(0, length).Select(position => rows.All(row => !IsText(row.Elements[position]!))).ToList();
    return strings.Contains(true) && others.Contains(true) ? rows : null;
  }

  /// <summary>Whether an expression is a string literal or a template.</summary>
  private static bool IsText(Node element) => element is StringLiteral or TemplateLiteral;

  /// <summary>The read of a constant position of a row, below its length, or null.</summary>
  private static MemberExpression? Position(Node? read, Node row, int length)
    => read is MemberExpression { Computed: true, Property: NumericLiteral { Value: var at } } member && member.Object == row
      && at >= 0 && at < length && at == System.Math.Floor(at) ? member : null;

  /// <summary>Whether the node above a read stores into it, steps it, deletes it, calls it or takes it apart.</summary>
  private static bool IsWritten(MemberExpression read, Node? above) => above switch {
    AssignmentExpression assignment => assignment.Left == read,
    UpdateExpression => true,
    UnaryExpression { Operator: Operator.Delete } => true,
    CallExpression call => call.Callee == read,
    ForInStatement each => each.Left == read,
    ForOfStatement each => each.Left == read,
    ArrayPattern or ObjectPattern or AssignmentPattern or RestElement => true,
    _ => false
  };

  /// <summary>Whether an identifier names a key rather than reading a variable.</summary>
  private static bool IsKey(Identifier name, Node? parent) => parent switch {
    MemberExpression { Computed: false } member => member.Property == name,
    Property { Computed: false } property => property.Key == name,
    MethodDefinition { Computed: false } method => method.Key == name,
    PropertyDefinition { Computed: false } field => field.Key == name,
    _ => false
  };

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
