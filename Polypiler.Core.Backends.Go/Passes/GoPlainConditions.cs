using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Conditions as Go spells them: <c>a == nil || *a == ""</c> for <c>!(a != nil &amp;&amp; *a != "")</c> (#3995), <c>b</c> for
/// <c>b != false</c>, <c>len(a) == 0</c> for <c>0 == len(a)</c> (#4200), and no <c>if</c> around nothing (#3996): <c>if c { }</c> goes where <c>c</c> only asks, and
/// <c>if c { } else { s }</c> is <c>if !c { s }</c>.
/// </summary>
public static class GoPlainConditions {

  /// <summary>A package with such conditions.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    var asking = tree.Declarations.OfType<GoFuncDecl>().Where(OnlyAsks).Select(helper => helper.Name).ToHashSet(StringComparer.Ordinal);
    return tree with {
      Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function && GoSyntaxRewriter.Declared(function.Body).ToHashSet(StringComparer.Ordinal) is var variables
        ? function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, Plain, statements => Filled(statements, asking, variables)) }
        : declaration)]
    };
  }

  #region Negations

  private static GoExpr? Plain(GoExpr expression) => expression switch {
    GoUnary { Op: "!" } not => Negated(Of(not.Operand)),
    GoBinary { Op: "==" or "!=", Left.Type: { } type, Right: GoIdent { Name: "true" or "false" } constant } test when type == IrType.Bool
      => test.Op == "==" == (constant.Name == "true") ? Of(test.Left) : Negated(Of(test.Left)),
    // Not of an order: 0 <= i && i < n is how Go spells a range.
    GoBinary { Op: "==" or "!=" } test when IsLiteral(test.Left) && !IsLiteral(test.Right) => test with { Left = Of(test.Right), Right = test.Left },
    GoBinary { Op: "&&" or "||" } both => Joined(Of(both.Left), both.Op, Of(both.Right)),
    _ => null
  };

  private static bool IsLiteral(GoExpr value) => value is GoInt or GoFloat or GoString or GoUnary { Op: "-", Operand: GoInt or GoFloat };

  private static GoExpr Of(GoExpr expression) => (GoExpr)GoSyntaxRewriter.Replace(expression, Plain);

  /// <summary>The opposite of a truth value, inside it where that asks for no more <c>!</c> than the one in front.</summary>
  private static GoExpr Negated(GoExpr value) => Opposite(value) is (var inside, <= 1) ? inside : Not(value);

  private static (GoExpr Value, int Nots) Opposite(GoExpr value) {
    switch (value) {
      case GoUnary { Op: "!" } not:
        return (not.Operand, 0);
      case GoBinary { Op: "==" or "!=" } test:
        return (test with { Op = test.Op == "==" ? "!=" : "==" }, 0);
      // Not of floats: neither a < b nor a >= b holds for a number that is none.
      case GoBinary { Op: "<" or "<=" or ">" or ">=", Left.Type: { IsFloat: false } } order:
        return (order with { Op = order.Op switch { "<" => ">=", "<=" => ">", ">" => "<=", _ => "<" } }, 0);
      case GoBinary { Op: "&&" or "||" } both:
        var ((left, first), (right, second)) = (Opposite(both.Left), Opposite(both.Right));
        return (Joined(left, both.Op == "&&" ? "||" : "&&", right), first + second);
      default:
        return (Not(value), 1);
    }
  }

  private static GoUnary Not(GoExpr value) => new("!", value) { Type = IrType.Bool };

  /// <summary><c>a || b || c</c>, as Go reads it without parentheses.</summary>
  private static GoBinary Joined(GoExpr first, string op, GoExpr second)
    => second is GoBinary more && more.Op == op ? more with { Left = Joined(first, op, more.Left) } : new GoBinary(first, op, second) { Type = IrType.Bool };

  #endregion

  #region Choices around nothing

  private static IReadOnlyList<GoStmt> Filled(IReadOnlyList<GoStmt> statements, IReadOnlySet<string> asking, IReadOnlySet<string> variables) {
    var output = new List<GoStmt>(statements.Count);
    foreach (var statement in statements)
      switch (statement) {
        case GoIf { Then.Statements.Count: 0, Else: GoBlockStmt { Leading.IsNone: true, Body: { Statements.Count: > 0 } body } } choice:
          output.Add(choice with { Condition = Negated(choice.Condition), Then = body, Else = null });
          break;
        case GoIf { Init: null, Then.Statements.Count: 0, Else: null or GoBlockStmt { Body.Statements.Count: 0 }, Leading.Comments.Count: 0 } choice
          // A variable of the body may have no other reader, and Go asks for one.
          when Asks(choice.Condition, asking) && !GoSyntaxRewriter.Names(choice.Condition).Any(variables.Contains):
          break;
        default:
          output.Add(statement);
          break;
      }

    return output;
  }

  /// <summary>Whether a condition neither writes nor traps, so that nobody can tell whether it was asked.</summary>
  private static bool Asks(GoExpr condition, IReadOnlySet<string> asking) => condition switch {
    GoIdent or GoInt or GoString or GoFloat => true,
    GoUnary { Op: "!", Operand: var operand } => Asks(operand, asking),
    GoBinary { Op: "&&" or "||" or "<" or "<=" or ">" or ">=" } both => Asks(both.Left, asking) && Asks(both.Right, asking),
    // Of two interfaces that hold what Go cannot compare, == panics.
    GoBinary { Op: "==" or "!=", Right: GoIdent { Name: "nil" } or GoInt or GoString or GoFloat } test => Asks(test.Left, asking),
    GoCall { Callee: GoIdent { Name: var name }, Arguments: var arguments } => asking.Contains(name) && arguments.All(argument => Asks(argument, asking)),
    _ => false
  };

  /// <summary>Whether a helper only looks at the class of an object: tests for nil and a switch over the type, no write and no trap.</summary>
  private static bool OnlyAsks(GoFuncDecl helper) => helper.IsHelper && GoSyntaxRewriter.DescendantsAndSelf(helper.Body).All(node => node switch {
    GoCall call => call is { Callee: GoSelector { Target: GoIdent, Name: "Object" }, Arguments.Count: 0 },
    GoSelector { Name: var name } => name == "Object",
    GoTypeAssert { AssertedType: GoIdent { Name: var type } } => type == "type",
    GoBinary { Op: "==" or "!=", Right: GoIdent { Name: "nil" } } => true,
    GoBlock or GoIf or GoReturn or GoSwitch or GoCaseClause or GoIdent or GoStar => true,
    _ => false
  }) && helper.Body.Statements is [GoIf { Condition: GoBinary { Op: "==", Left: GoIdent, Right: GoIdent { Name: "nil" } }, Then.Statements: [GoReturn] }, ..];

  #endregion

}
