using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0141 for bytes that are appended (#3453): <c>t := unpack32LE(x)</c> and <c>l = append(l, t...)</c>,
/// where the function makes a slice of the bytes of a word, are <c>l = binary.LittleEndian.AppendUint32(l, x)</c>. The
/// function is known by its body, never by its name.
/// </summary>
public static class GoWordAppends {

  /// <summary>
  /// The oldest profile written so. <c>AppendUint32</c> is of Go 1.19, but a profile between two of
  /// <see cref="GoProfile.Names"/> writes what the older one does.
  /// </summary>
  internal const int Oldest = 21;

  /// <summary>A function that gives the bytes of its parameter.</summary>
  /// <param name="Order">The byte order as <c>encoding/binary</c> names it.</param>
  /// <param name="Count">How many bytes.</param>
  /// <param name="Parameter">The type of the parameter.</param>
  /// <param name="IsPointer">Whether the result is a pointer to the slice.</param>
  internal sealed record Word(string Order, int Count, string Parameter, bool IsPointer) {

    /// <summary>The type of the word.</summary>
    public string Type => "uint" + (8 * this.Count);

    /// <summary>A slice with the bytes of a value behind it.</summary>
    /// <param name="list">The slice.</param>
    /// <param name="value">The value, of the type of the word.</param>
    public GoCall AppendedTo(GoExpr list, GoExpr value) => new(new GoSelector(new GoSelector(new GoIdent("binary"), this.Order), "AppendUint" + (8 * this.Count)), [list, value]);

  }

  /// <summary>What appends the bytes a variable holds.</summary>
  /// <param name="List">The slice appended to.</param>
  /// <param name="Statements">How many statements do it.</param>
  private readonly record struct Append(GoExpr List, int Statements);

  private static readonly Dictionary<string, int> _widths = new(StringComparer.Ordinal) {
    ["uint8"] = 8, ["uint16"] = 16, ["uint32"] = 32, ["uint64"] = 64, ["int8"] = 8, ["int16"] = 16, ["int32"] = 32, ["int64"] = 64
  };

  /// <summary>What a word may call and still be read later: conversions and the length of a slice.</summary>
  private static readonly HashSet<string> _pure = new(_widths.Keys, StringComparer.Ordinal) { "int", "uint", "float32", "float64", "len" };

  /// <summary>A package with the appends of the bytes of a word written as those of the word.</summary>
  /// <param name="tree">The package, helpers and declarations in one file.</param>
  /// <param name="profile">The Go to write.</param>
  /// <param name="applied">Is told each append.</param>
  /// <returns>The package, the same one where nothing changes.</returns>
  public static GoFile Run(GoFile tree, GoProfile profile, Action<string> applied) {
    ArgumentNullException.ThrowIfNull(tree);
    ArgumentNullException.ThrowIfNull(profile);
    ArgumentNullException.ThrowIfNull(applied);
    if (profile.Minor < Oldest)
      return tree;

    var words = tree.Declarations.OfType<GoFuncDecl>().Where(function => function is { IsHelper: false, Receiver: null })
      .Select(function => (function.Name, Word: Unpacked(function))).Where(pair => pair.Word is not null).ToDictionary(pair => pair.Name, pair => pair.Word!, StringComparer.Ordinal);
    if (words.Count == 0)
      return tree;

    var constants = Constants(tree);
    return tree with { Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl function ? new Caller(words, constants, function, applied).Rewritten() : declaration)] };
  }

  /// <summary>The names in a package that may stand in a constant: Go converts none to a type it does not fit.</summary>
  /// <param name="tree">The package.</param>
  internal static HashSet<string> Constants(GoFile tree) => tree.Declarations.OfType<GoConstDecl>().SelectMany(constant => constant.Spec.Names).Concat(_pure).Append("math").ToHashSet(StringComparer.Ordinal);

  /// <summary>The word a function gives the bytes of; <see langword="null"/> for any other function.</summary>
  /// <param name="function">The function.</param>
  /// <param name="isArray">Whether it gives them as an array, <c>[4]uint8</c>, not as a slice.</param>
  internal static Word? Unpacked(GoFuncDecl function, bool isArray = false) {
    if (function.Signature.Parameters is not [{ Names: [var name], FieldType: GoIdent { Name: var type } }] || !_widths.TryGetValue(type, out var width))
      return null;

    var (result, isPointer) = function.Body.Statements switch {
      [GoReturn { Results: [var only] }] => Literal(only, isArray),
      [GoAssign { Left: [GoIdent { Name: var written }], Op: "=" or "&=", Right: [var masked] } mask, GoReturn { Results: [var only] }] when written == name && Literal(only, isArray) is { Bytes: { } bytes } literal
        && Keeps(mask.Op == "=" ? masked : new GoBinary(mask.Left[0], "&", masked), name, 8 * bytes.Elements.Count)
        => literal,
      _ => (null, false)
    };
    if (result is null || result.Elements.Count is not (2 or 4 or 8) || 8 * result.Elements.Count > width)
      return null;

    var places = result.Elements.Select(element => Place(element, name)).ToList();
    var isLittle = places.Select((place, index) => place == index).All(matches => matches);
    return isLittle || places.Select((place, index) => place == places.Count - 1 - index).All(matches => matches)
      ? new(isLittle ? "LittleEndian" : "BigEndian", places.Count, type, isPointer)
      : null;
  }

  /// <summary>The new slice or array of bytes an expression makes, and whether it gives a pointer to it.</summary>
  private static (GoComposite? Bytes, bool IsPointer) Literal(GoExpr result, bool isArray) => result switch {
    GoComposite { LiteralType: GoArrayType { Length: var length, Element: GoIdent { Name: "uint8" } } } bytes when (isArray ? length is GoInt { Value: var count } && count == bytes.Elements.Count : length is null) => (bytes, false),
    GoUnary { Op: "&", Operand: GoComposite operand } when !isArray => (Literal(operand, false).Bytes, true),
    _ => (null, false)
  };

  /// <summary>Whether <c>w &amp; mask</c> keeps the low bits of the parameter.</summary>
  private static bool Keeps(GoExpr value, string name, int bits)
    => value is GoBinary { Left: GoIdent { Name: var read }, Op: "&", Right: GoInt { Value: var mask } } && read == name && (~mask & ((BigInteger.One << bits) - 1)).IsZero;

  /// <summary>Which byte of the parameter <c>uint8(w >> 8k)</c> is; -1 for anything else.</summary>
  private static int Place(GoExpr element, string name) => element is not GoCall { Callee: GoIdent { Name: "uint8" }, Arguments: [var value] } ? -1 : value switch {
    GoIdent { Name: var read } when read == name => 0,
    GoBinary { Left: GoIdent { Name: var read }, Op: ">>", Right: GoInt { Value: var shift } } when read == name && shift % 8 == 0 && shift <= 56 => (int)shift / 8,
    _ => -1
  };

  /// <summary>One function with the calls in it.</summary>
  private sealed class Caller {

    private readonly Dictionary<string, Word> _words;
    private readonly HashSet<string> _constants;
    private readonly GoFuncDecl _function;
    private readonly Action<string> _applied;
    private readonly Dictionary<string, int> _uses;

    /// <summary>The variables that hold a pointer to a slice made for them, and no other.</summary>
    private readonly HashSet<string> _made;

    public Caller(Dictionary<string, Word> words, HashSet<string> constants, GoFuncDecl function, Action<string> applied) {
      (this._words, this._constants, this._function, this._applied) = (words, constants, function, applied);
      this._uses = GoSyntaxRewriter.Names(function.Body).GroupBy(name => name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
      this._made = [];
      if (!this._uses.Keys.Any(words.ContainsKey))
        return;

      var nodes = GoSyntaxRewriter.DescendantsAndSelf(function.Body).ToList();
      var assigned = nodes.OfType<GoAssign>().SelectMany(assignment => assignment.Left.OfType<GoIdent>().Select(place => (place.Name, IsMade: assignment is { Op: ":=", Left.Count: 1, Right: [GoUnary { Op: "&", Operand: GoComposite }] })));
      this._made.UnionWith(assigned.GroupBy(pair => pair.Name, StringComparer.Ordinal).Where(group => group.All(pair => pair.IsMade)).Select(group => group.Key));
      // Whoever has the address of the variable may put nil into it.
      this._made.ExceptWith(nodes.OfType<GoUnary>().Where(unary => unary.Op == "&").Select(unary => unary.Operand).OfType<GoIdent>().Select(name => name.Name));
    }

    /// <summary>The function with the appends written as those of a word; the same where there is none.</summary>
    public GoFuncDecl Rewritten()
      => this._uses.Keys.Any(this._words.ContainsKey) ? this._function with { Body = (GoBlock)GoSyntaxRewriter.Replace(this._function.Body, _ => null, this.Statements) } : this._function;

    private IReadOnlyList<GoStmt> Statements(IReadOnlyList<GoStmt> statements) {
      var output = statements.ToList();
      for (var index = 0; index < output.Count; ++index) {
        if (output[index] is not GoAssign { Left: [GoIdent { Name: var held }], Op: ":=", Right: [GoCall { Callee: GoIdent { Name: var called }, Arguments: [var value] }] } call || !this._words.TryGetValue(called, out var word))
          continue;

        var at = output.FindIndex(index + 1, statement => GoSyntaxRewriter.Names(statement).Contains(held));
        if (at < 0 || Appended(output, at, held, word) is not var (list, count) || this._uses[held] != 1 + output.Skip(at).Take(count).Sum(statement => Count(statement, held)))
          continue;

        this._applied($"{called} into '{this._function.Name}'");
        // Go converts no constant to a type it does not fit.
        var moves = at == index + 1 && IsRepeatable(value) && (word.Parameter == word.Type || !GoSyntaxRewriter.Names(value).All(this._constants.Contains)) && (!MayPanic(value) || !this.MayPanicAsList(list));
        var read = moves ? value : new GoIdent(held);
        if (word.Parameter != word.Type)
          read = new GoCall(new GoIdent(word.Type), [read]);

        output.RemoveRange(at + 1, count - 1);
        output[at] = new GoAssign([list], "=", [word.AppendedTo(list, read)]) { Leading = moves && call.Leading != GoTrivia.None ? call.Leading : output[at].Leading };
        if (moves)
          output.RemoveAt(index);
        else
          output[index] = call with { Right = [HasType(value) ? value : new GoCall(new GoIdent(word.Parameter), [value])] };
      }

      return output;
    }

    /// <summary>Whether a value has a type of its own in Go; a literal takes the one of the parameter.</summary>
    private static bool HasType(GoExpr value) => value switch {
      GoIdent or GoIndex or GoStar or GoCall => true,
      GoSelector selector => selector.Target is not GoIdent { Name: "math" },
      GoUnary unary => HasType(unary.Operand),
      GoBinary { Op: "<<" or ">>" } shift => HasType(shift.Left),
      GoBinary binary => HasType(binary.Left) || HasType(binary.Right),
      _ => false
    };

    private static int Count(GoNode node, string name) => GoSyntaxRewriter.Names(node).Count(read => read == name);

    /// <summary>What appends every byte a variable holds, in order and to one slice, from a statement on.</summary>
    private static Append? Appended(IReadOnlyList<GoStmt> statements, int at, string held, Word word) {
      var bytes = word.IsPointer ? (GoExpr)new GoStar(new GoIdent(held)) : new GoIdent(held);
      var length = new GoCall(new GoIdent("len"), [bytes]);
      // There are bytes, whatever the word is.
      if (statements[at] is GoIf { Init: null, Else: null, Condition: GoBinary { Op: ">", Right: GoInt { Value.IsZero: true } } test, Then.Statements: [var guarded] } && IsSame(test.Left, length))
        return Appended([guarded], 0, held, word);

      if (Values(statements[at]) is not var (list, values, isSpread))
        return null;

      if (isSpread)
        return values is [var all] && (IsSame(all, bytes) || (all is GoSliceExpr { Low: null, High: GoInt { Value: var high } } part && IsSame(part.Target, bytes) && high == word.Count && (part.Max is null || IsSame(part.Max, length)))) ? new(list, 1) : null;

      var (found, next) = (values.ToList(), at + 1);
      while (found.Count < word.Count && next < statements.Count && Values(statements[next]) is (var other, var more, false) && IsSame(other, list)) {
        found.AddRange(more);
        ++next;
      }

      return found.Count == word.Count && found.Select((element, index) => element is GoIndex { Index: GoInt { Value: var place } } read && place == index && IsSame(read.Target, bytes)).All(matches => matches)
        ? new(list, next - at)
        : null;
    }

    /// <summary>The slice a statement appends to, and the values.</summary>
    private static (GoExpr List, IReadOnlyList<GoExpr> Values, bool IsSpread)? Values(GoStmt statement)
      => statement is GoAssign { Left: [var list], Op: "=", Right: [GoCall { Callee: GoIdent { Name: "append" }, Arguments: [var first, ..] } call] } && IsSame(list, first) && IsRepeatable(list) ? (list, [.. call.Arguments.Skip(1)], call.Spread) : null;

    private static bool IsSame(GoNode left, GoNode right) => GoSyntaxRewriter.Shape(left) == GoSyntaxRewriter.Shape(right);

    /// <summary>Whether an expression gives the same later, where nothing writes in between: it calls nothing of the program.</summary>
    private static bool IsRepeatable(GoExpr value) => GoSyntaxRewriter.DescendantsAndSelf(value).All(node => node switch {
      GoCall { Callee: GoIdent { Name: var name } } => _pure.Contains(name),
      GoCall { Callee: GoSelector { Target: GoIdent { Name: "bits" }, Name: var name } } => !name.StartsWith("Div", StringComparison.Ordinal) && !name.StartsWith("Rem", StringComparison.Ordinal),
      GoCall or GoFuncLit => false,
      _ => true
    });

    /// <summary>Whether evaluating an expression that calls nothing of the program may panic.</summary>
    private static bool MayPanic(GoExpr value) => GoSyntaxRewriter.DescendantsAndSelf(value).Any(node => node switch {
      GoSelector { Target: GoIdent { Name: "bits" } } => false,
      GoIndex or GoStar or GoSliceExpr or GoSelector or GoTypeAssert => true,
      GoBinary { Op: "/" or "%" or "<<" or ">>" } operation => operation.Right is not GoInt { Value.IsZero: false },
      _ => false
    });

    /// <summary>Whether reading the slice appended to may panic: a pointer may be <c>nil</c>, unless it was made here.</summary>
    private bool MayPanicAsList(GoExpr list) => !(list is GoStar { Operand: GoIdent { Name: var name } } && this._made.Contains(name)) && MayPanic(list);

  }

}
