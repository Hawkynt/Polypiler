using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Copies of a part of a slice that are only read. <c>block := slice0(data, i, i+8)</c>, where a function
/// of the module copies the elements between two bounds, and <c>block := slices.Clone(data[i:j])</c> are the part itself
/// where nothing writes, keeps or gives back <c>block</c>, and nothing writes <c>data</c> as long as <c>block</c> can be
/// named. The bounds are those of the function: it gives the part itself where nobody needs the copy, else a twin of it
/// does. What a function does is read off its body, not off its name.
/// </summary>
public static class GoReadParts {

  /// <summary>The types a store into an element can only be a store into the whole element of.</summary>
  private static readonly HashSet<string> _scalars = new(StringComparer.Ordinal) { "bool", "string", "int", "uint", "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "float32", "float64" };

  /// <summary>A package without the copies of parts that are only read.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package, the same one where nothing changes.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    var twins = tree.Declarations.OfType<GoFuncDecl>().Where(function => function is { IsHelper: false, Receiver: null }).Select(Twin).OfType<GoFuncDecl>().ToDictionary(twin => twin.Name, StringComparer.Ordinal);
    if (twins.Count == 0 && !tree.Declarations.Any(declaration => !declaration.IsHelper && GoSyntaxRewriter.DescendantsAndSelf(declaration).Any(node => node is GoCall { Spread: true, Arguments: [GoComposite { Elements.Count: 0 }, GoSliceExpr] })))
      return tree;

    var taken = Named(tree.Declarations);
    var names = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var name in twins.Keys) {
      names[name] = GoNaming.Free("part" + name[name.TrimEnd([.. "0123456789"]).Length..], taken.Contains);
      taken.Add(names[name]);
    }

    var slices = new GoOwnedSlices(tree, names.Values);
    var elements = twins.ToDictionary(twin => twin.Key, twin => ((GoIdent)((GoArrayType)twin.Value.Signature.Parameters[0].FieldType).Element).Name, StringComparer.Ordinal);
    var declarations = tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function ? new Caller(slices, names, elements, function).Rewritten() : declaration).ToList();
    var used = Named(declarations);

    // A function nobody asks for a copy any more gives the part itself, under its own name.
    var alone = names.Where(pair => used.Contains(pair.Value) && !used.Contains(pair.Key) && !char.IsUpper(pair.Key[0])).ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
    var written = new List<GoDecl>();
    foreach (var declaration in declarations)
      if (declaration is not GoFuncDecl { Receiver: null, Name: var name } || !names.TryGetValue(name, out var part) || !used.Contains(part))
        written.Add(alone.Count > 0 && declaration is GoFuncDecl { IsHelper: false } caller ? caller with { Body = (GoBlock)GoSyntaxRewriter.Replace(caller.Body, Own) } : declaration);
      else if (alone.ContainsKey(part))
        written.Add(twins[name]);
      else
        written.AddRange([declaration, twins[name] with { Name = part }]);

    GoExpr? Own(GoExpr expression) => expression is GoIdent { Name: var called } callee && alone.TryGetValue(called, out var own) ? callee with { Name = own } : null;
    return tree with { Declarations = written };
  }

  private static HashSet<string> Named(IEnumerable<GoDecl> declarations)
    => declarations.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).SelectMany(node => node is GoIdent { Name: var name } ? [name] : GoSyntaxRewriter.Declared(node, false)).ToHashSet(StringComparer.Ordinal);

  /// <summary>
  /// The function that gives the part another one copies: <c>r := []T{}</c>, once <c>r = append(r, l[i:j]...)</c> and
  /// <c>return r</c> or <c>return &amp;r</c>; <see langword="null"/> for a function that does something else.
  /// </summary>
  private static GoFuncDecl? Twin(GoFuncDecl function) {
    if (function.TypeParameters.Count > 0 || function.Signature.Parameters is not [{ Names: [var list, ..], FieldType: GoArrayType { Length: null, Element: GoIdent { Name: var element } } }, ..] || !_scalars.Contains(element)
      || function.Body.Statements is not [.., GoIf { Init: null, Else: null, Then.Statements: [GoAssign { Op: "=", Left: [GoIdent { Name: var made } place], Right: [GoCall { Spread: true, Callee: GoIdent { Name: "append" }, Arguments: [GoIdent { Name: var first }, GoSliceExpr { Target: GoIdent { Name: var source } } range] }] } append] } test, GoReturn { Results: [var result] } last]
      || source != list || first != made || !(result is GoIdent { Name: var plain } && plain == made || result is GoUnary { Op: "&", Operand: GoIdent { Name: var pointed } } && pointed == made))
      return null;

    var front = function.Body.Statements.Take(function.Body.Statements.Count - 2).ToList();
    if (front.Count(statement => statement is GoAssign { Op: ":=", Left: [GoIdent { Name: var name }], Right: [GoComposite { LiteralType: GoArrayType { Length: null }, Elements.Count: 0 }] } && name == made) != 1
      || GoSyntaxRewriter.Names(function.Body).Count(name => name == made) != 4 || front.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).Any(node => node is GoReturn or GoFuncLit or GoCall { Callee: not GoIdent }))
      return null;

    return function with { Body = function.Body with { Statements = [.. front, test with { Then = test.Then with { Statements = [append with { Right = [range] }] } }, last] } };
  }

  /// <summary>One function whose copies are looked at.</summary>
  private sealed class Caller(GoOwnedSlices slices, Dictionary<string, string> twins, Dictionary<string, string> elements, GoFuncDecl function) {

    /// <summary>A name no variable has: what stands for a copy no variable holds.</summary>
    private const string Held = "·";

    private readonly GoOwnedSlices.Function _facts = slices.Of(function);

    /// <summary>The copies that are not needed.</summary>
    private readonly HashSet<GoExpr> _idle = new(ReferenceEqualityComparer.Instance);

    public GoFuncDecl Rewritten() {
      // Asked of the function as it is: a part of a part is named no longer than the part, so all answers hold at once.
      var nodes = GoSyntaxRewriter.DescendantsAndSelf(function.Body).ToList();
      if (!nodes.Any(node => node is GoExpr copy && this.Source(copy) is not null))
        return function;

      foreach (var statements in nodes.Select(node => node switch { GoBlock block => block.Statements, GoCaseClause clause => clause.Body, _ => null }).OfType<IReadOnlyList<GoStmt>>())
        for (var at = 0; at < statements.Count; ++at)
          this.Look(statements[at], statements.Skip(at + 1));

      // A node that stands in two places has two answers.
      this._idle.ExceptWith(nodes.OfType<GoExpr>().Where(this._idle.Contains).GroupBy(node => node, (IEqualityComparer<GoExpr>)ReferenceEqualityComparer.Instance).Where(group => group.Count() > 1).Select(group => group.Key));
      return this._idle.Count == 0 ? function : function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, expression => this.Part(expression, null)) };
    }

    private void Look(GoStmt statement, IEnumerable<GoStmt> following) {
      if (statement is GoAssign { Op: ":=", Left: [GoIdent { Name: var name }], Right: [var value] } && this.Pointed(value) is var copy && this.Source(copy) is { } whole && this.IsIdle(copy, [.. following], name, whole))
        this._idle.Add(copy);

      GoStmt? once = statement switch {
        GoAssign or GoExprStmt or GoReturn or GoVarStmt => statement,
        GoIf { Init: null, Condition: var condition } => new GoExprStmt(condition),
        _ => null
      };
      if (once is null)
        return;

      // The outer one first: where it is a part, what it is of is read as long as it is.
      foreach (var inner in GoSyntaxRewriter.DescendantsAndSelf(once).OfType<GoExpr>())
        if (!this._idle.Contains(inner) && this.Source(inner) is { } source && this.IsIdle(inner, [(GoStmt)GoSyntaxRewriter.Replace(once, expression => this.Part(expression, inner))], Held, source))
          this._idle.Add(inner);
    }

    /// <summary>What a new pointer leads to, <c>x</c> of <c>new(x)</c>; any other value itself.</summary>
    private GoExpr Pointed(GoExpr value) => value is GoCall { Callee: GoIdent { Name: "new" }, Arguments: [var held] } && !this._facts.Declares("new") ? held : value;

    private bool IsIdle(GoExpr copy, IReadOnlyList<GoStmt> readers, string name, GoExpr source)
      => this._facts.OnlyReads(readers, name, source, this.Element((GoCall)copy)) && (copy is GoCall { Callee: GoIdent { Name: not "append" } } || new ElementReads(slices).Are(readers, name, this._facts));

    /// <summary>The type of what is copied, one of <see cref="_scalars"/>.</summary>
    private string Element(GoCall copy) => elements.GetValueOrDefault(((GoIdent)copy.Callee).Name) ?? ((GoIdent)((GoArrayType)((GoComposite)copy.Arguments[0]).LiteralType!).Element).Name;

    /// <summary>What stands in the place of a copy that is not needed; <see langword="null"/> for anything else.</summary>
    private GoExpr? Part(GoExpr expression, GoExpr? held) {
      if (ReferenceEquals(expression, held))
        return new GoIdent(Held);

      if (!this._idle.Contains(expression))
        return null;

      var call = (GoCall)expression;
      IReadOnlyList<GoExpr> arguments = [.. call.Arguments.Select(argument => (GoExpr)GoSyntaxRewriter.Replace(argument, inner => this.Part(inner, held)))];
      return call.Callee is GoIdent callee && twins.TryGetValue(callee.Name, out var twin) ? call with { Callee = callee with { Name = twin }, Arguments = arguments } : arguments[1];
    }

    /// <summary>The slice an expression copies a part of; <see langword="null"/> for an expression that copies none.</summary>
    private GoExpr? Source(GoExpr expression) => expression switch {
      GoCall { Callee: GoIdent { Name: var name }, Arguments: [var list, ..] } when twins.ContainsKey(name) && !this._facts.Declares(name) => list,
      GoCall { Callee: GoIdent { Name: "append" }, Spread: true, Arguments: [GoComposite { LiteralType: GoArrayType { Length: null, Element: GoIdent { Name: var element } }, Elements.Count: 0 }, GoSliceExpr part] } when _scalars.Contains(element) => part,
      _ => null
    };

  }

  /// <summary>
  /// Whether statements ask a slice for its elements and its length alone, also in the functions they give it to:
  /// <c>append([]T{}, x[i:j]...)</c> is there where <c>x</c> is <c>nil</c>, and <c>x[i:j]</c> is not.
  /// </summary>
  private sealed class ElementReads(GoOwnedSlices slices) {

    /// <summary>The parameters looked at already.</summary>
    private readonly HashSet<(GoFuncDecl Function, string Parameter)> _seen = [];

    public bool Are(IReadOnlyList<GoStmt> readers, string name, GoOwnedSlices.Function function) {
      bool Is(GoExpr? expression) => expression is GoIdent { Name: var read } && read == name;
      bool IsPiece(GoExpr expression) => Is(expression) || expression is GoSliceExpr { Target: var whole } && Is(whole);
      int Read(GoCall call) => call switch { { Callee: GoIdent { Name: "len" or "append" or "copy" } } or { Callee: GoSelector { Target: GoSelector { Target: GoIdent { Name: "binary" } } } } => call.Arguments.Count(IsPiece),
        _ => call.Arguments.Where((argument, place) => IsPiece(argument) && this.AreOf(slices.Bodies(call, function), place)).Count()
      };
      var nodes = readers.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).ToList();
      return nodes.Count(node => node is GoExpr use && Is(use)) == nodes.Sum(node => node switch {
        GoIndex { Target: var target } when Is(target) => 1,
        GoRange { Over: var over } when Is(over) => 1,
        GoCall call => Read(call),
        _ => 0
      });
    }

    private bool AreOf(IReadOnlyList<GoFuncDecl> bodies, int place) => bodies.Count > 0 && bodies.All(body => {
      var names = body.Signature.Parameters.SelectMany(parameter => parameter.Names).ToList();
      return place < names.Count && (!this._seen.Add((body, names[place])) || this.Are(body.Body.Statements, names[place], slices.Of(body)));
    });

  }

}
