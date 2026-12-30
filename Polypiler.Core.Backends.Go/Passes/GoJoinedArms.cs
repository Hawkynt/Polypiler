using System;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Two arms in a row that do the same are one (#3973): <c>if a { x } else if b { x }</c> is <c>if a || b { x }</c>, whose
/// second condition is asked for only where the first is false, as before.
/// </summary>
public static class GoJoinedArms {

  /// <summary>A package without arms that repeat the one in front.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    return tree with {
      Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function
        ? function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, statements => [.. statements.Select(Joined)]) }
        : declaration)]
    };
  }

  private static GoStmt Joined(GoStmt statement) {
    if (statement is not GoIf { Else: GoIf otherwise } choice)
      return statement;

    var next = (GoIf)Joined(otherwise);
    return next is { Init: null, Leading.IsNone: true } && !HasComment(choice.Then) && !HasComment(next.Then) && GoSyntaxRewriter.Shape(choice.Then) == GoSyntaxRewriter.Shape(next.Then)
      ? choice with { Condition = Either(choice.Condition, next.Condition), Else = next.Else }
      : choice with { Else = next };
  }

  /// <summary><c>a || b || c</c>, as Go reads it without parentheses.</summary>
  private static GoBinary Either(GoExpr first, GoExpr second)
    => second is GoBinary { Op: "||" } more ? more with { Left = Either(first, more.Left) } : new GoBinary(first, "||", second) { Type = IrType.Bool };

  private static bool HasComment(GoBlock arm) => GoSyntaxRewriter.DescendantsAndSelf(arm).OfType<GoStmt>().Any(statement => statement.Leading.Comments.Count > 0);

}
