using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Word = Polypiler.Core.Backends.Go.Passes.GoWordAppends.Word;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0141 for the bytes of words that are joined (#4347): <c>return join(unpack32LE(a), unpack32LE(b))</c>, where
/// a function of the module copies two lists into a new one, makes one slice of the whole length and appends each word to
/// it by <c>encoding/binary</c>. Such a function that is still called copies with Go's own <c>copy</c>. What a function
/// does is read off its body, not off its name.
/// </summary>
/// <remarks>
/// Not <c>slices.Concat</c>: for the few bytes of a block it takes longer than the function. The function copies its lists
/// when both are computed, an append in its turn. So a list stands beside words only where no part writes anything.
/// </remarks>
public static class GoJoinedWords {

  /// <summary>One part of a joined list.</summary>
  /// <param name="Value">The list; of a word its value.</param>
  /// <param name="Word">What gives the bytes; <see langword="null"/> for a list.</param>
  /// <param name="Declaration">The statement that declares the array of the word; <see langword="null"/> where it is called in place.</param>
  private readonly record struct Part(GoExpr Value, Word? Word, GoStmt? Declaration = null);

  /// <summary>A package with the words it joins appended to one slice.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <param name="profile">The Go to write.</param>
  /// <param name="appends">Whether the words are appended, or only the functions that join written with <c>copy</c>.</param>
  /// <param name="applied">Is told each function with such words.</param>
  /// <returns>The package, the same one where nothing changes.</returns>
  public static GoFile Run(GoFile tree, GoProfile profile, bool appends, Action<string> applied) {
    ArgumentNullException.ThrowIfNull(tree);
    ArgumentNullException.ThrowIfNull(profile);
    ArgumentNullException.ThrowIfNull(applied);
    var own = tree.Declarations.OfType<GoFuncDecl>().Where(function => function is { IsHelper: false, Receiver: null }).ToList();
    var joiners = own.Select(function => (function.Name, Joined: Copying(function))).Where(pair => pair.Joined is not null).ToDictionary(pair => pair.Name, pair => pair.Joined!, StringComparer.Ordinal);
    if (joiners.Count == 0)
      return tree;

    // What a missing list does is left to the function.
    var plain = joiners.Values.Where(function => IsBytes(function.Signature.Results[0].FieldType) && !GoSyntaxRewriter.Names(function.Body).Any(IsCheck)).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    var declarations = tree.Declarations.Select(declaration => declaration is GoFuncDecl { Receiver: null, Name: var name } && joiners.TryGetValue(name, out var joined) ? joined : declaration).ToList();
    if (!appends || profile.Minor < GoWordAppends.Oldest || plain.Count == 0)
      return tree with { Declarations = declarations };

    var arrays = Known(own, function => GoWordAppends.Unpacked(function, true));
    var words = Known(own, function => GoWordAppends.Unpacked(function) is { IsPointer: false } word ? word : Through(function, arrays));
    var quiet = GoJoinedLists.Quiet(tree.Declarations.OfType<GoFuncDecl>().Where(function => function.Receiver is null).ToDictionary(function => function.Name, StringComparer.Ordinal));
    var constants = GoWordAppends.Constants(tree);
    var written = declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function && !joiners.ContainsKey(function.Name) ? new Caller(function, plain, words, arrays, quiet, constants, applied).Rewritten() : declaration).ToList();

    // A private function whose last call is gone goes with it, and then the one only that called.
    var before = Named(declarations);
    while (written.Find(declaration => declaration is GoFuncDecl { Receiver: null, Name: var name } && (joiners.ContainsKey(name) || words.ContainsKey(name) || arrays.ContainsKey(name)) && !char.IsUpper(name[0]) && before.Contains(name) && !Named(written).Contains(name)) is { } unused)
      written.Remove(unused);

    return tree with { Declarations = written };
  }

  private static HashSet<string> Named(IEnumerable<GoDecl> declarations) => declarations.SelectMany(GoSyntaxRewriter.Names).ToHashSet(StringComparer.Ordinal);

  private static Dictionary<string, Word> Known(IEnumerable<GoFuncDecl> functions, Func<GoFuncDecl, Word?> read)
    => functions.Select(function => (function.Name, Word: read(function))).Where(pair => pair.Word is not null).ToDictionary(pair => pair.Name, pair => pair.Word!, StringComparer.Ordinal);

  /// <summary>The word of a function that gives the array of another one as a slice: <c>out := array(w)</c>, <c>return out[:]</c>.</summary>
  private static Word? Through(GoFuncDecl function, Dictionary<string, Word> arrays)
    => function is {
      Signature.Parameters: [{ Names: [var parameter] }],
      Body.Statements: [GoAssign { Left: [GoIdent { Name: var held }], Op: ":=", Right: [GoCall { Callee: GoIdent { Name: var called }, Arguments: [GoIdent { Name: var read }] }] }, GoReturn { Results: [var result] }]
    } && parameter == read && Whole(result) == held ? arrays.GetValueOrDefault(called) : null;

  /// <summary>The variable <c>x</c> of <c>x[:]</c>; <see langword="null"/> for anything else.</summary>
  private static string? Whole(GoExpr value) => value is GoSliceExpr { Target: GoIdent { Name: var name }, Low: null, High: null, Max: null } ? name : null;

  private static bool IsBytes(GoExpr type) => type is GoArrayType { Length: null, Element: GoIdent { Name: "uint8" } };

  private static bool IsCheck(string name) => name.StartsWith("plyNotNil", StringComparison.Ordinal);

  /// <summary>
  /// A function that makes a slice of the length of its two parameters and copies both into it, with the copies of Go;
  /// <see langword="null"/> for a function that does something else.
  /// </summary>
  private static GoFuncDecl? Copying(GoFuncDecl function) {
    if (function is not {
      Signature: { Parameters: var fields, Results: [{ FieldType: GoArrayType { Length: null } type }] },
      Body.Statements: [
        GoAssign { Left: [GoIdent { Name: var made }], Op: ":=", Right: [GoCall { Callee: GoIdent { Name: "make" }, Arguments: [var kind, GoBinary { Op: "+", Left: var front, Right: var behind }] }] } first,
        GoExprStmt { Expression: GoCall { Callee: GoIdent { Name: var copy }, Arguments: [GoIdent { Name: var head }, GoIdent { Name: var start }] } },
        GoExprStmt { Expression: GoCall { Callee: GoIdent { Name: var copyToo }, Arguments: [GoIdent { Name: var tail }, GoCall { Callee: GoIdent { Name: var from }, Arguments: [GoIdent { Name: var rest }, var position] }] } },
        GoReturn { Results: [GoIdent { Name: var returned }] }]
    })
      return null;

    var parameters = fields.SelectMany(field => field.Names.Select(name => (Name: name, Type: field.FieldType))).ToList();
    var shape = GoSyntaxRewriter.Shape(type);
    if (parameters is not [var left, var right] || new[] { left.Type, right.Type, kind }.Any(other => GoSyntaxRewriter.Shape(other) != shape)
      || Length(front, left.Name) is not { } leftLength || Length(behind, right.Name) is not { } rightLength || Length(position, left.Name) is not { } at
      || !IsCopy(copy) || !IsCopy(copyToo) || !from.StartsWith("plySliceFrom", StringComparison.Ordinal)
      || head != left.Name || tail != right.Name || start != made || rest != made || returned != made)
      return null;

    var target = new GoIdent(made);
    List<GoStmt> statements = [
      first with { Right = [new GoCall(new GoIdent("make"), [kind, new GoBinary(leftLength, "+", rightLength)])] },
      new GoExprStmt(new GoCall(new GoIdent("copy"), [target, new GoIdent(head)])),
      new GoExprStmt(new GoCall(new GoIdent("copy"), [new GoSliceExpr(target, at, null), new GoIdent(tail)])),
      new GoReturn([target])
    ];
    return function with { Body = function.Body with { Statements = statements } };

    static bool IsCopy(string name) => name.StartsWith("plyCopy", StringComparison.Ordinal);
  }

  /// <summary>The length of a list as an <c>int</c>, with the test for a missing one; <see langword="null"/> for anything else.</summary>
  private static GoCall? Length(GoExpr value, string list) => value switch {
    GoCall { Callee: GoIdent { Name: "int32" }, Arguments: [var inner] } => Length(inner, list),
    GoCall { Callee: GoIdent { Name: "len" }, Arguments: [GoIdent { Name: var read }] } length when read == list => length,
    GoCall { Callee: GoIdent { Name: "len" }, Arguments: [GoCall { Callee: GoIdent { Name: var check }, Arguments: [GoIdent { Name: var read }] }] } length when read == list && IsCheck(check) => length,
    _ => null
  };

  /// <summary>One function with the statements that join words in it.</summary>
  private sealed class Caller(GoFuncDecl function, HashSet<string> joiners, Dictionary<string, Word> words, Dictionary<string, Word> arrays, HashSet<string> quiet, HashSet<string> constants, Action<string> applied) {

    /// <summary>The names no new variable may have.</summary>
    private readonly HashSet<string> _taken = [.. GoSyntaxRewriter.Names(function), .. GoSyntaxRewriter.Declared(function)];

    public GoFuncDecl Rewritten()
      => this._taken.Overlaps(joiners) ? function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, this.Statements) } : function;

    private IReadOnlyList<GoStmt> Statements(IReadOnlyList<GoStmt> statements) {
      var output = new List<GoStmt>();
      foreach (var statement in statements) {
        var (joined, name) = statement switch {
          GoReturn { Results: [GoCall result] } => (result, null),
          GoAssign { Left: [GoIdent { Name: var variable }], Op: ":=", Right: [GoCall value] } => (value, variable),
          _ => ((GoCall?)null, (string?)null)
        };
        if (joined is null || this.Parts(joined, output) is not { } parts || name is not null && parts.Exists(part => GoSyntaxRewriter.Names(part.Value).Contains(name))) {
          output.Add(statement);
          continue;
        }

        output.RemoveAll(other => parts.Exists(part => ReferenceEquals(part.Declaration, other)));
        output.AddRange(Appends(parts, name ?? this.Fresh(), statement));
        applied($"{parts.Count(part => part.Word is not null)} words into '{function.Name}'");
      }

      return output;
    }

    private static IEnumerable<GoStmt> Appends(List<Part> parts, string name, GoStmt statement) {
      var list = new GoIdent(name);
      var bytes = parts.Sum(part => part.Word?.Count ?? (part.Value as GoComposite)?.Elements.Count ?? 0);
      var lengths = parts.Where(part => part is { Word: null, Value: not GoComposite }).Select(part => (GoExpr)new GoCall(new GoIdent("len"), [part.Value is GoSliceExpr whole ? whole.Target : part.Value]));
      yield return new GoAssign([list], ":=", [new GoCall(new GoIdent("make"), [new GoArrayType(null, new GoIdent("uint8")), new GoInt(0), lengths.Append(new GoInt(bytes)).Aggregate((sum, length) => new GoBinary(sum, "+", length))])]) { Leading = statement.Leading };
      foreach (var part in parts)
        if (part.Word is { } word)
          yield return new GoAssign([list], "=", [word.AppendedTo(list, part.Value)]) { Leading = part.Declaration?.Leading ?? GoTrivia.None };
        else if (part.Value is not GoComposite literal)
          yield return new GoAssign([list], "=", [new GoCall(new GoIdent("append"), [list, part.Value]) { Spread = true }]);
        else if (literal.Elements.Count > 0)
          yield return new GoAssign([list], "=", [new GoCall(new GoIdent("append"), [list, .. literal.Elements])]);

      if (statement is GoReturn result)
        yield return result with { Results = [list], Leading = GoTrivia.None };
    }

    /// <summary>What a call joins, in its order; <see langword="null"/> where it is no word, or something that cannot be appended in its turn.</summary>
    private List<Part>? Parts(GoCall joined, List<GoStmt> before) {
      var lists = Lists(joined).ToList();
      if (lists.Count == 1)
        return null;

      var declared = this.Declared(before);
      var parts = new List<Part>();
      foreach (var list in lists)
        if (list is GoCall { Callee: GoIdent { Name: var called }, Arguments: [var argument] }) {
          if (!words.TryGetValue(called, out var word) || this.Value(argument, word) is not { } value)
            return null;

          parts.Add(new(value, word));
        } else if (Whole(list) is { } array && declared.TryGetValue(array, out var part) && this.Reads(array) == 2)
          parts.Add(part);
        else if (IsPlace(list))
          parts.Add(new(list, null));
        else
          return null;

      if (!parts.Exists(part => part.Word is not null))
        return null;

      // Where a part writes, a list is copied when all are computed, and the array of a word is made where it stands.
      if (parts.Exists(part => part.Word is null || part.Declaration is not null) && !parts.TrueForAll(part => GoStoredValues.IsPure(part.Value, quiet)))
        return null;

      // Of two values that may panic the first one does.
      var moved = parts.Where(part => part.Declaration is not null).Select(part => before.FindIndex(statement => ReferenceEquals(statement, part.Declaration))).ToList();
      return moved.SequenceEqual(moved.Order()) || !parts.Exists(part => GoStoredValues.MayTrap(part.Value)) ? parts : null;
    }

    private IEnumerable<GoExpr> Lists(GoExpr value)
      => value is GoCall { Callee: GoIdent { Name: var name }, Arguments: [var left, var right] } && joiners.Contains(name) ? Lists(left).Concat(Lists(right)) : [value];

    /// <summary>The arrays of words declared directly in front of a statement, of values that write nothing.</summary>
    private Dictionary<string, Part> Declared(List<GoStmt> before) {
      var declared = new Dictionary<string, Part>(StringComparer.Ordinal);
      for (var index = before.Count - 1; index >= 0; --index) {
        if (before[index] is not GoAssign { Left: [GoIdent { Name: var name }], Op: ":=", Right: [GoCall { Callee: GoIdent { Name: var called }, Arguments: [var argument] }] } || !arrays.TryGetValue(called, out var word) || !GoStoredValues.IsPure(argument, quiet))
          break;

        if (this.Value(argument, word) is { } value)
          declared[name] = new(value, word, before[index]);
      }

      return declared;
    }

    private int Reads(string name) => GoSyntaxRewriter.Names(function.Body).Count(read => read == name);

    /// <summary>The argument as the word <c>encoding/binary</c> takes; <see langword="null"/> for a constant Go would not convert.</summary>
    private GoExpr? Value(GoExpr argument, Word word)
      => word.Parameter == word.Type ? argument
        : GoStoredValues.HasOpenShift(argument) || GoSyntaxRewriter.Names(argument).All(constants.Contains) ? null
        : new GoCall(new GoIdent(word.Type), [argument]);

    /// <summary>A list that is there: a variable, a field of one, a whole array, or a literal.</summary>
    private static bool IsPlace(GoExpr list) => list switch {
      GoIdent { Name: var name } => name != "nil",
      GoStar { Operand: GoIdent } or GoSelector { Target: GoIdent } => true,
      GoComposite { LiteralType: { } type } literal => IsBytes(type) && !literal.Elements.Any(element => element is GoKeyValue),
      _ => Whole(list) is not null
    };

    private string Fresh() {
      var name = "out";
      for (var number = 2; !this._taken.Add(name); ++number)
        name = $"out{number}";

      return name;
    }

  }

}
