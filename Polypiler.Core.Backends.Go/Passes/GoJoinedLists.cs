using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Lists that are joined (#4335): <c>slices.Concat(a, b)</c>, or <c>append(append([]T{}, a...), b...)</c>, for
/// <c>*joined(joined(&amp;[]T{}, &amp;a), &amp;b)</c>, one call of a function of the module for each spread of <c>[...a, ...b]</c>.
/// What such a function does is read off its body, not off its name.
/// </summary>
/// <remarks>
/// <c>slices.Concat</c> reads its parts when all of them are computed and gives <c>nil</c> where none has an element. So it
/// stands only where no part can write to one in front of it, and in a package that never asks whether a slice of that
/// element is <c>nil</c>. <c>append</c> copies one part before the next is computed, and is never <c>nil</c>.
/// </remarks>
public static class GoJoinedLists {

  /// <summary>A function that appends all elements of its second list to the first and returns that one.</summary>
  /// <param name="IsPointer">Whether it takes the second list by a pointer, not as a slice.</param>
  /// <param name="Check">The function that panics where the second list is missing; <see langword="null"/> where nothing asks.</param>
  private sealed record Joiner(bool IsPointer, string? Check);

  /// <summary>A package with its joined lists written as one expression.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <param name="hasConcat">Whether the profile has <c>slices.Concat</c>.</param>
  /// <param name="hasNew">Whether the profile has <c>new(x)</c>, which a list that stays a pointer needs.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree, bool hasConcat, bool hasNew) {
    ArgumentNullException.ThrowIfNull(tree);
    var functions = tree.Declarations.OfType<GoFuncDecl>().Where(function => function.Receiver is null).ToDictionary(function => function.Name, StringComparer.Ordinal);
    var joiners = functions.Values.Where(function => !function.IsHelper).Select(function => (function.Name, Joiner: Of(function))).Where(pair => pair.Joiner is not null).ToDictionary(pair => pair.Name, pair => pair.Joiner!, StringComparer.Ordinal);
    if (joiners.Count == 0)
      return tree;

    var quiet = Quiet(functions);
    var asked = new Dictionary<string, bool>(StringComparer.Ordinal);
    List<GoDecl> written = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } own && !joiners.ContainsKey(own.Name) ? own with { Body = Rewritten(own.Body) } : declaration)];

    // A private function nothing names any more goes.
    var named = written.Where(declaration => !IsJoiner(declaration)).SelectMany(GoSyntaxRewriter.Names).ToHashSet(StringComparer.Ordinal);
    return tree with { Declarations = [.. written.Where(declaration => !IsJoiner(declaration) || named.Contains(((GoFuncDecl)declaration).Name) || char.IsUpper(((GoFuncDecl)declaration).Name[0]))] };

    bool IsJoiner(GoDecl declaration) => declaration is GoFuncDecl { Receiver: null, Name: var name } && joiners.ContainsKey(name);

    T Rewritten<T>(T node) where T : GoNode => (T)GoSyntaxRewriter.Replace(node, expression => expression switch {
      GoStar { Operand: GoCall call } => Joined(call),
      GoCall call when hasNew && Joined(call) is { } joined => new GoCall(new GoIdent("new"), [joined]) { Type = call.Type },
      _ => null
    });

    GoExpr? Joined(GoCall call) {
      if (Parts(call) is not (var made, { Count: > 0 } parts))
        return null;

      var isFilled = made.Elements.Count > 0 || parts.Exists(part => part is GoComposite { Elements.Count: > 0 });
      List<GoExpr> all = made.Elements.Count > 0 ? [made, .. parts] : parts;
      if (hasConcat && all.Count > 1 && all.Skip(1).All(part => GoStoredValues.IsPure(part, quiet)) && (isFilled || !AsksForNil((GoArrayType)made.LiteralType!)))
        return new GoCall(new GoSelector(new GoIdent("slices"), "Concat"), all);

      // Of names, whose lengths are read for nothing: one slice of the whole length, not one that grows.
      var empty = all.Count > 1 && all.TrueForAll(part => part is GoIdent or GoStar { Operand: GoIdent })
        ? new GoCall(new GoIdent("make"), [made.LiteralType!, new GoInt(0), all.Select(part => (GoExpr)new GoCall(new GoIdent("len"), [part])).Aggregate((sum, length) => new GoBinary(sum, "+", length))])
        : (GoExpr)made;
      return parts.Aggregate(empty, (joined, part) => new GoCall(new GoIdent("append"), [joined, part]) { Spread = true });
    }

    // The new list a chain of calls starts with, and the slices appended to it.
    (GoComposite Made, List<GoExpr> Parts)? Parts(GoExpr chain) {
      if (chain is GoUnary { Op: "&", Operand: GoComposite { LiteralType: GoArrayType { Length: null } } made })
        return (Rewritten(made), []);

      if (chain is not GoCall { Callee: GoIdent { Name: var name }, Arguments: [var list, var part] } || !joiners.TryGetValue(name, out var joiner) || Parts(list) is not var (first, parts))
        return null;

      // A part that is joined itself, `[...[...a, ...b], ...c]`: its own parts.
      if (joiner.Check is null && (joiner.IsPointer ? part : part is GoStar { Operand: var pointer } ? pointer : null) is { } inner && Parts(inner) is var (nested, more))
        return (first, [.. parts, .. nested.Elements.Count > 0 ? [nested] : Array.Empty<GoExpr>(), .. more]);

      return (first, [.. parts, Slice(Rewritten(part), joiner)]);
    }

    bool AsksForNil(GoArrayType type) {
      var shape = GoSyntaxRewriter.Shape(type);
      return asked.TryGetValue(shape, out var known) ? known : asked[shape] = new Types(tree).Any(shape);
    }
  }

  /// <summary>The slice a joiner reads.</summary>
  private static GoExpr Slice(GoExpr part, Joiner joiner) {
    var slice = !joiner.IsPointer ? part : part switch {
      GoUnary { Op: "&", Operand: var operand } => operand,
      GoCall { Callee: GoIdent { Name: "new" }, Arguments: [var value] } => value,
      _ => new GoStar(part)
    };
    return joiner.Check is { } check ? new GoCall(new GoIdent(check), [slice]) : slice;
  }

  /// <summary>
  /// What a function appends; <see langword="null"/> where it does something else than <c>*r = append(*r, p...)</c>, whether
  /// it asks for the length of <c>p</c> first or not, and <c>return r</c>.
  /// </summary>
  private static Joiner? Of(GoFuncDecl function) {
    if (function is not { Signature: { Parameters: var fields, Results: [{ FieldType: GoStar { Operand: GoArrayType { Length: null } type } }] }, Body.Statements: [var first, GoReturn { Results: [GoIdent { Name: var returned }] }] })
      return null;

    var parameters = fields.SelectMany(field => field.Names.Select(name => (Name: name, Type: field.FieldType))).ToList();
    if (parameters is not [var list, var part] || list.Name != returned || !IsSame(list.Type, new GoStar(type)))
      return null;

    var (condition, append) = first is GoIf { Init: null, Else: null, Condition: var tested, Then.Statements: [var only] } ? (tested, only) : (null, first);
    var isPointer = IsSame(part.Type, new GoStar(type));
    if (!isPointer && !IsSame(part.Type, type))
      return null;

    GoExpr whole = isPointer ? new GoStar(new GoIdent(part.Name)) : new GoIdent(part.Name);
    var target = new GoStar(new GoIdent(list.Name));
    if (!IsSame(append, new GoAssign([target], "=", [new GoCall(new GoIdent("append"), [target, whole]) { Spread = true }])))
      return null;

    return condition switch {
      null => new(isPointer, null),
      GoBinary { Op: ">", Left: GoCall { Callee: GoIdent { Name: "len" }, Arguments: [var counted] }, Right: GoInt { Value.IsZero: true } } => IsSame(counted, whole) ? new(isPointer, null)
        : counted is GoCall { Callee: GoIdent { Name: var check }, Arguments: [var checkedOne] } && check.StartsWith("plyNotNil", StringComparison.Ordinal) && IsSame(checkedOne, whole) ? new(isPointer, check) : null,
      _ => null
    };
  }

  private static bool IsSame(GoNode first, GoNode second) => GoSyntaxRewriter.Shape(first) == GoSyntaxRewriter.Shape(second);

  /// <summary>The types of what a package compares with <c>nil</c>, as its declarations give them.</summary>
  private sealed class Types {

    /// <summary>The steps from a variable to the declaration that gives its type, at most.</summary>
    private const int Steps = 6;

    private readonly List<GoFuncDecl> _functions;

    /// <summary>The types of the results by the name of a function or a method.</summary>
    private readonly ILookup<string, GoExpr> _results;

    /// <summary>The types of the fields of all structs by their names.</summary>
    private readonly ILookup<string, GoExpr> _fields;

    /// <summary>What the variables of the package are declared with.</summary>
    private readonly ILookup<string, GoNode> _globals;

    public Types(GoFile tree) {
      this._functions = [.. tree.Declarations.OfType<GoFuncDecl>()];
      this._results = this._functions.Where(function => function.Signature.Results.Count == 1).ToLookup(function => function.Name, function => function.Signature.Results[0].FieldType, StringComparer.Ordinal);
      this._fields = tree.Declarations.OfType<GoTypeDecl>().SelectMany(GoSyntaxRewriter.DescendantsAndSelf).OfType<GoStructType>().SelectMany(type => type.Fields).SelectMany(field => field.Names.Select(name => (Name: name, field.FieldType))).ToLookup(field => field.Name, field => field.FieldType, StringComparer.Ordinal);
      this._globals = Given(tree.Declarations.OfType<GoVarDecl>());
    }

    /// <summary>Whether something asks if a slice of a type is <c>nil</c>, or may do so.</summary>
    /// <param name="type">The shape of the type.</param>
    public bool Any(string type) => this._functions.Exists(function => {
      if (function.IsHelper && function.Name.StartsWith("plyNotNil", StringComparison.Ordinal))
        return function.Signature.Parameters.Any(parameter => GoSyntaxRewriter.Shape(parameter.FieldType) == type);

      var compared = GoSyntaxRewriter.DescendantsAndSelf(function.Body).OfType<GoBinary>().Where(test => test is { Op: "==" or "!=", Right: GoIdent { Name: "nil" } }).Select(test => test.Left).ToList();
      if (compared.Count == 0)
        return false;

      var given = Given([function]);
      return compared.Exists(value => value.Type is not { IsArray: false, IsList: false } && this.Of(value, given, Steps).Any(found => found is null || GoSyntaxRewriter.Shape(found) == type));
    });

    /// <summary>The types and the values names are declared with in some trees.</summary>
    private static ILookup<string, GoNode> Given(IEnumerable<GoNode> trees) => trees.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).SelectMany(node => node switch {
      GoField field => field.Names.Select(name => (Name: name, Given: (GoNode)field.FieldType)),
      GoValueSpec { SpecType: { } type } spec => spec.Names.Select(name => (name, (GoNode)type)),
      GoValueSpec { SpecType: null } spec => spec.Names.Zip(spec.Values, (name, value) => (name, (GoNode)new GoExprStmt(value))),
      GoAssign { Op: ":=" } assignment when assignment.Left.Count == assignment.Right.Count => assignment.Left.OfType<GoIdent>().Zip(assignment.Right, (name, value) => (name.Name, (GoNode)new GoExprStmt(value))),
      // Two results, or the element of a loop.
      _ => GoSyntaxRewriter.Declared(node, false).Select(name => (name, (GoNode)new GoExprStmt(new GoIdent("nil"))))
    }).ToLookup(pair => pair.Item1, pair => pair.Item2, StringComparer.Ordinal);

    /// <summary>The types an expression may have by the names in it; <see langword="null"/> among them for one that is not found.</summary>
    private IEnumerable<GoExpr?> Of(GoExpr value, ILookup<string, GoNode> given, int steps) {
      IEnumerable<GoExpr?> Found(IEnumerable<GoExpr?> types) => types.DefaultIfEmpty(null);
      return steps == 0 ? [null] : value switch {
        GoIdent { Name: var name } => Found((given.Contains(name) ? given[name] : this._globals[name]).SelectMany(node => node is GoExprStmt { Expression: var first } ? this.Of(first, given, steps - 1) : [(GoExpr)node])),
        GoUnary { Op: "&", Operand: var place } => [new GoStar(place)],
        GoCall { Callee: GoIdent { Name: "new" }, Arguments: [var made] } => [new GoStar(made)],
        GoCall { Callee: GoIdent { Name: var function } } => Found(this._results[function]),
        GoCall { Callee: GoSelector { Name: var method } } => Found(this._results[method]),
        GoSelector { Name: var field } => Found(this._fields[field]),
        GoComposite { LiteralType: { } type } => [type],
        GoStar { Operand: var pointer } => this.Of(pointer, given, steps - 1).Select(type => (type as GoStar)?.Operand),
        GoIndex { Target: var list } => this.Of(list, given, steps - 1).Select(type => (type as GoArrayType)?.Element),
        _ => [null]
      };
    }

  }

  /// <summary>
  /// The functions that write to nothing but variables of their own, each of which holds a number or a slice the function
  /// made: a part of a list that is copied, a sum of bytes.
  /// </summary>
  internal static HashSet<string> Quiet(Dictionary<string, GoFuncDecl> functions) {
    var quiet = functions.Values.Where(function => !function.IsHelper && Writes(function)).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    while (quiet.RemoveWhere(name => !Calls(functions[name]).All(call => call is GoIdent { Name: var called } && (called is "append" or "make" || quiet.Contains(called) || GoStoredValues.IsPure(new GoCall(call, []))))) > 0) { }
    return quiet;

    static IEnumerable<GoExpr> Calls(GoFuncDecl function) => GoSyntaxRewriter.DescendantsAndSelf(function.Body).OfType<GoCall>().Select(call => call.Callee);

    static bool Writes(GoFuncDecl function) {
      var nodes = GoSyntaxRewriter.DescendantsAndSelf(function.Body).ToList();
      var own = GoSyntaxRewriter.Declared(function.Body).ToHashSet(StringComparer.Ordinal);
      var made = nodes.OfType<GoAssign>().Where(assignment => assignment is { Op: ":=", Left: [GoIdent], Right: [GoComposite or GoCall { Callee: GoIdent { Name: "make" } }] }).Select(assignment => ((GoIdent)assignment.Left[0]).Name).ToHashSet(StringComparer.Ordinal);
      return nodes.All(node => node switch {
        GoFuncLit or GoDefer => false,
        GoAssign assignment => assignment.Left.All(place => place is GoIdent { Name: var name } && own.Contains(name)) && (assignment.Op == ":=" || !assignment.Left.OfType<GoIdent>().Any(name => made.Contains(name.Name)) || assignment.Right is [GoCall { Callee: GoIdent { Name: "append" }, Arguments: [GoIdent { Name: var grown }, ..] }] && made.Contains(grown)),
        GoIncDec { Target: var target } => target is GoIdent { Name: var name } && own.Contains(name),
        GoCall { Callee: GoIdent { Name: "append" }, Arguments: [var list, ..] } => list is GoIdent { Name: var name } && made.Contains(name),
        _ => true
      });
    }
  }

}
