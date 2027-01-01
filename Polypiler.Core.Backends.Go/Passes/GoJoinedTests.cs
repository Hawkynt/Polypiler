using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Two tests of one value around a flag, which the compiler of Go joins wrongly (#4517, go 1.18 to 1.27):
/// <code>
/// t := n > 5
/// if t {
///   t = n > 7
///   n++
/// }
/// if t { … }
/// </code>
/// <c>fuseComparisons</c> of <c>cmd/compile/internal/ssa</c> makes one comparison of the two and drops the way on which the
/// first one fails, with the value <c>n</c> has there: <c>n</c> is counted up for 3 as well. An <c>else</c> that sets the
/// flag to what it is gives that way a block of its own, and the tests stay two.
/// </summary>
public static class GoJoinedTests {

  /// <summary>What the arm says of itself.</summary>
  private const string Reason = "Without this arm the compiler (golang 1.18 to 1.27) joins both tests and loses a value.";

  /// <summary>A package without such tests.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    return tree with { Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function ? Apart(function) : declaration)] };
  }

  private static GoFuncDecl Apart(GoFuncDecl function) {
    Values? values = null;
    return function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, Apart) };

    IReadOnlyList<GoStmt> Apart(IReadOnlyList<GoStmt> statements) {
      for (var index = 0; index + 1 < statements.Count; ++index)
        if (statements[index] is GoIf { Init: null, Else: null } first && Flag(first.Condition) is var (flag, isSet) && Condition(statements[index + 1]) is { } next && GoSyntaxRewriter.Names(next).Contains(flag)
          && (values ??= new(function)).AreJoined(first.Then, flag)) {
          var keeps = new GoAssign([new GoIdent(flag)], "=", [new GoIdent(isSet ? "false" : "true")]) { Leading = new(0, [Reason]) };
          statements = [.. statements.Take(index), first with { Else = new GoBlockStmt(new([keeps])) }, .. statements.Skip(index + 1)];
        }

      return statements;
    }
  }

  /// <summary>The variable a condition is, and whether the branch runs where it is set.</summary>
  private static (string Name, bool IsSet)? Flag(GoExpr condition) => condition switch {
    GoIdent { Name: var name } => (name, true),
    GoUnary { Op: "!", Operand: GoIdent { Name: var name } } => (name, false),
    _ => null
  };

  private static GoExpr? Condition(GoStmt statement) => statement switch {
    GoIf { Init: null } choice => choice.Condition,
    GoFor { Init: null } loop => loop.Condition,
    _ => null
  };

  /// <summary>The variables of a function by the values they are given.</summary>
  private sealed class Values(GoFuncDecl function) {

    private readonly ILookup<string, GoExpr> _given = Given(function).ToLookup(pair => pair.Name, pair => pair.Value, StringComparer.Ordinal);

    private static IEnumerable<(string Name, GoExpr Value)> Given(GoNode node) => GoSyntaxRewriter.DescendantsAndSelf(node).SelectMany(part => part switch {
      GoAssign { Op: "=" or ":=", Left: [GoIdent { Name: var name }], Right: [var value] } => [(name, value)],
      GoValueSpec { Names: [var name], Values: [var value] } => [(name, value)],
      _ => Array.Empty<(string, GoExpr)>()
    });

    /// <summary>Whether a branch sets its flag by a comparison of what the flag was set by, and another variable beside it.</summary>
    public bool AreJoined(GoBlock branch, string flag) {
      var inner = Given(branch).Where(pair => pair.Name == flag).Select(pair => pair.Value).ToList();
      if (inner.Count == 0 || !WritesAnother(branch, flag))
        return false;

      // The branch is rebuilt already: its values are those of the function by their shape, each once.
      var before = this._given[flag].ToList();
      foreach (var shape in inner.Select(GoSyntaxRewriter.Shape))
        before.RemoveAt(before.FindIndex(value => GoSyntaxRewriter.Shape(value) == shape));

      return inner.SelectMany(this.Compared).Intersect(before.SelectMany(this.Compared), StringComparer.Ordinal).Any();
    }

    /// <summary>Whether a branch gives a variable from outside another value than the flag.</summary>
    private static bool WritesAnother(GoBlock branch, string flag) {
      var own = GoSyntaxRewriter.Declared(branch).Append(flag).Append("_").ToHashSet(StringComparer.Ordinal);
      return GoSyntaxRewriter.DescendantsAndSelf(branch).SelectMany(node => node switch { GoAssign { Op: not ":=" } assignment => assignment.Left, GoIncDec step => [step.Target], _ => [] })
        .OfType<GoIdent>().Any(place => !own.Contains(place.Name));
    }

    /// <summary>What the comparisons in a condition compare, literals aside, each as the text of the value it comes from.</summary>
    private IEnumerable<string> Compared(GoExpr condition) => GoSyntaxRewriter.DescendantsAndSelf(condition).SelectMany(node => node switch {
      GoBinary { Op: "<" or "<=" or ">" or ">=" or "==" or "!=" } comparison => [comparison.Left, comparison.Right],
      GoCall { Callee: GoSelector { Target: GoIdent { Name: "math" }, Name: "IsNaN" } } test => test.Arguments,
      _ => Array.Empty<GoExpr>()
    }).Where(operand => operand is not (GoInt or GoFloat or GoString or GoUnary { Operand: GoInt or GoFloat } or GoIdent { Name: "nil" or "true" or "false" }))
      .Select(operand => GoSyntaxRewriter.Shape(this.Source(operand, 8)));

    /// <summary>The value a variable that is given one only once comes from, through as many others.</summary>
    private GoExpr Source(GoExpr value, int depth) => depth > 0 && value is GoIdent { Name: var name } && this._given[name].Take(2).ToList() is [var only] ? this.Source(only, depth - 1) : value;

  }

}
