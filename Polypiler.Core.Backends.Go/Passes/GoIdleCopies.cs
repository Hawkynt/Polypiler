using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Copies nobody needs (#3906). The lists and the arrays of the IR are different types, so what goes from one to the
/// other is copied: of a slice nobody else holds the copy is the slice itself, and a copy that is only read, by the
/// statement it stands in or the next one, is what it was made of.
/// </summary>
public static class GoIdleCopies {

  /// <summary>A package without the copies nobody needs.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <param name="isOrdered">Whether the program can tell two traps of one statement apart; a copy that is only read then stays, since it traps before the rest.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree, bool isOrdered) {
    ArgumentNullException.ThrowIfNull(tree);
    static bool Copies(GoDecl declaration) => declaration is GoFuncDecl { IsHelper: false } function && GoSyntaxRewriter.DescendantsAndSelf(function.Body).Any(node => node is GoExpr copy && GoOwnedSlices.IsCopy(copy, out _));
    if (!tree.Declarations.Any(Copies))
      return tree;

    var slices = new GoOwnedSlices(tree);
    return tree with { Declarations = [.. tree.Declarations.Select(declaration => Copies(declaration) ? new Function(slices, (GoFuncDecl)declaration, isOrdered).Rewritten() : declaration)] };
  }

  /// <summary>One function whose copies are looked at.</summary>
  private sealed class Function(GoOwnedSlices slices, GoFuncDecl function, bool isOrdered) {

    private GoOwnedSlices.Function _facts = slices.Of(function);

    /// <summary>Whether a variable was joined with another since the function was looked at.</summary>
    private bool _isStale;

    public GoFuncDecl Rewritten() {
      function = function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, this.Made) };
      do {
        this._isStale = false;
        this._facts = slices.Of(function);
        function = function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, this.Joined) };
      } while (this._isStale);

      if (!isOrdered)
        function = function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, this.Read) };

      return function;
    }

    /// <summary>What stands in the place of the copy of a slice a call has made; <see langword="null"/> for anything else.</summary>
    private GoExpr? Made(GoExpr expression)
      => GoOwnedSlices.IsCopy(expression, out var source) && this._facts.Owners(source) is { Count: 0 } ? (GoExpr)GoSyntaxRewriter.Replace(source, this.Made) : null;

    #region Variables

    /// <summary>Statements in which the copy of a variable of the block that nothing names again is the variable; one a time, since what is known of both is of one then.</summary>
    private IReadOnlyList<GoStmt> Joined(IReadOnlyList<GoStmt> statements) {
      if (this._isStale)
        return statements;

      for (var at = 1; at < statements.Count; ++at)
        foreach (var copy in Copies(statements[at])) {
          if (!GoOwnedSlices.IsCopy(copy, out var source) || Variable(source) is not { } held || this._facts.Owners(source) is null
            || Uses(statements[at], held) != 1 || statements.Skip(at + 1).Any(later => Uses(later, held) > 0) || Declaration(statements, at, held) is not (>= 0 and var made))
            continue;

          this._isStale = true;
          var output = statements.ToList();
          if (source is GoIdent && statements[at] is GoAssign { Op: ":=", Left: [GoIdent { Name: var name }], Right: [var whole] } && ReferenceEquals(whole, copy) && this.IsOnlyName(name) && this.IsOnlyName(held)
            && statements[made] is GoAssign && !statements.Take(at).Any(earlier => Uses(earlier, name) > 0)) {
            output.RemoveAt(at);
            var (kept, gone) = IsTemporary(held) && !IsTemporary(name) ? (name, held) : (held, name);
            return [.. output.Select(statement => Renamed(statement, gone, kept))];
          }

          output[at] = Replaced(statements[at], copy, source);
          return output;
        }

      return statements;
    }

    /// <summary>The copies a statement makes once, in front of all it writes: those of a statement without a block.</summary>
    private static IEnumerable<GoExpr> Copies(GoStmt statement)
      => statement is GoAssign or GoExprStmt or GoReturn or GoVarStmt ? GoSyntaxRewriter.DescendantsAndSelf(statement).OfType<GoExpr>().Where(node => GoOwnedSlices.IsCopy(node, out _)) : [];

    private static string? Variable(GoExpr source) => source switch {
      GoIdent { Name: var name } => name,
      GoStar { Operand: GoIdent { Name: var pointer } } => pointer,
      _ => null
    };

    /// <summary>Where a block declares a variable in front of a statement, or -1.</summary>
    private static int Declaration(IReadOnlyList<GoStmt> statements, int before, string name)
      => statements.Take(before).ToList().FindLastIndex(statement => statement is GoAssign { Op: ":=" } or GoVarStmt && GoOwnedSlices.Function.Declarations(statement, name) > 0);

    private bool IsOnlyName(string name) => GoOwnedSlices.Function.Declarations(function, name) == 1;

    /// <summary>Whether a name is one the writer has given: <c>t</c>, <c>t12</c>, <c>spill3</c>.</summary>
    private static bool IsTemporary(string name) => name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9') is "t" or "spill";

    private static GoStmt Renamed(GoStmt statement, string from, string to) => (GoStmt)GoSyntaxRewriter.Replace(statement, expression => expression is GoIdent { Name: var name } identifier && name == from ? identifier with { Name = to } : null);

    #endregion

    #region Copies that are only read

    private IReadOnlyList<GoStmt> Read(IReadOnlyList<GoStmt> statements) {
      var output = new List<GoStmt>();
      foreach (var statement in statements.Reverse()) {
        var reader = this.WithoutArguments(statement);
        // What follows is rewritten already, so a copy may have come to stand in front of its reader.
        if (output.Count > 0 && this.ReadBy(reader, output) is { } next)
          output[^1] = this.WithoutArguments(next);
        else
          output.Add(reader);
      }

      output.Reverse();
      return output;
    }

    /// <summary>A statement that reads what the copies among the arguments of its calls are made of.</summary>
    private GoStmt WithoutArguments(GoStmt statement) => Copies(statement).Any() && this.IsQuiet(statement) ? (GoStmt)GoSyntaxRewriter.Replace(statement, this.Reading) : statement;

    private GoExpr? Reading(GoExpr expression) => expression is GoCall call && call.Arguments.Any(argument => GoOwnedSlices.IsCopy(argument, out _))
      ? call with { Arguments = [.. call.Arguments.Select((argument, place) => IsPlainCopy(argument, out var source) && slices.OnlyReads(call, place, this._facts) ? source : (GoExpr)GoSyntaxRewriter.Replace(argument, this.Reading))] }
      : null;

    /// <summary>The next statement with what a variable is a copy of in the place of the variable, which it alone names; <see langword="null"/> where it needs the copy.</summary>
    /// <param name="statement">The statement in front.</param>
    /// <param name="following">The statements behind it, the last one first.</param>
    private GoStmt? ReadBy(GoStmt statement, List<GoStmt> following) {
      if (statement is not GoAssign { Op: ":=", Left: [GoIdent { Name: var name }], Right: [var copy] } || !IsPlainCopy(copy, out var source) || !this._facts.IsQuiet([source]))
        return null;

      var reader = following[^1];
      if (following.Sum(later => Uses(later, name)) != 1 || GoSyntaxRewriter.DescendantsAndSelf(reader).OfType<GoCall>().FirstOrDefault(call => call.Arguments.Any(IsVariable)) is not { } reading)
        return null;

      bool IsVariable(GoExpr expression) => expression is GoIdent { Name: var read } && read == name;
      var place = reading.Arguments.ToList().FindIndex(IsVariable);
      if (!(IsAppend(reader, reading) && place == 1) && !(this.IsQuiet(reader) && slices.OnlyReads(reading, place, this._facts)))
        return null;

      return Replaced(reader, reading.Arguments[place], source) with { Leading = new(Math.Max(statement.Leading.BlankLines, reader.Leading.BlankLines), [.. statement.Leading.Comments, .. reader.Leading.Comments]) };
    }

    /// <summary>Whether a statement appends all elements of a slice to a place, and nothing else: Go reads them before it writes one.</summary>
    private static bool IsAppend(GoStmt statement, GoCall call)
      => statement is GoAssign { Op: "=", Left: [var place], Right: [GoCall { Spread: true, Callee: GoIdent { Name: "append" }, Arguments: [var list, _] } whole] } && ReferenceEquals(whole, call)
        && !GoSyntaxRewriter.DescendantsAndSelf(place).Concat(GoSyntaxRewriter.DescendantsAndSelf(list)).Any(node => node is GoCall);

    /// <summary>Whether a statement evaluates every part of it once, and writes nothing before it has.</summary>
    private bool IsQuiet(GoStmt statement) => statement switch {
      GoAssign { Left: [var place], Right: [var value] } => this.AreQuiet(place, value),
      GoExprStmt { Expression: var expression } => this.AreQuiet(expression),
      GoReturn { Results: [var result] } => this.AreQuiet(result),
      GoVarStmt { Spec.Values: [var value] } => this.AreQuiet(value),
      _ => false
    };

    private bool AreQuiet(params GoExpr[] expressions) => this._facts.IsQuiet(expressions) && !expressions.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).Any(node => node is GoBinary { Op: "&&" or "||" });

    /// <summary>A copy that is absent where its source is, as <c>append([]T{}, x...)</c> is not.</summary>
    private static bool IsPlainCopy(GoExpr expression, out GoExpr source) => GoOwnedSlices.IsCopy(expression, out source) && (expression is GoCall { Callee: GoSelector } || source is GoStar);

    #endregion

    private static int Uses(GoNode node, string name) => GoSyntaxRewriter.Names(node).Count(used => used == name);

    private static GoStmt Replaced(GoStmt statement, GoExpr old, GoExpr other) => (GoStmt)GoSyntaxRewriter.Replace(statement, expression => ReferenceEquals(expression, old) ? other : null);

  }

}
