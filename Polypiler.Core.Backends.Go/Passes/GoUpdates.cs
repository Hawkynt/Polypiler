using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Steps of a value (#3901): <c>x = x op y</c> is <c>x op= y</c>, which by the Go specification means the same but
/// evaluates the place once. The writer does so where the IR has the operator on the place itself; what it narrows or
/// joins on the way is seen here, in the tree.
/// </summary>
public static class GoUpdates {

  private static readonly HashSet<string> _operators = new(StringComparer.Ordinal) { "+", "-", "*", "/", "%", "&", "|", "^", "<<", ">>", "&^" };

  /// <summary>What a place may call and still be evaluated once instead of twice.</summary>
  private static readonly HashSet<string> _pure = new(StringComparer.Ordinal) { "int", "uint", "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "float32", "float64", "len", "min", "max" };

  /// <summary>How the helpers that only convert a number are called.</summary>
  private static readonly string[] _conversions = ["plyFloatTo", "plyToInt32", "plyConv"];

  /// <summary>A package with every step of a value written as one.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    return tree with {
      Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function
        ? function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, statements => [.. statements.Select(Step)]) }
        : declaration)]
    };
  }

  private static GoStmt Step(GoStmt statement) => statement switch {
    GoAssign assignment => Updated(assignment),
    GoFor { Post: { } post } loop => loop with { Post = Step(post) },
    GoLabeled labeled => labeled with { Statement = Step(labeled.Statement) },
    _ => statement
  };

  private static GoStmt Updated(GoAssign assignment) {
    if (assignment is not { Op: "=", Left: [var place], Right: [GoBinary value] } || !_operators.Contains(value.Op) || !IsEvaluatedOnce(place) || Rest(value, GoSyntaxRewriter.Shape(place)) is not { } right)
      return assignment;

    return value.Op is "+" or "-" && right is GoInt { Value.IsOne: true }
      ? new GoIncDec(place, value.Op == "+") { Leading = assignment.Leading }
      : assignment with { Op = value.Op + "=", Right = [right] };
  }

  /// <summary>
  /// What is left of <c>x op a op b</c> without the place in front: <c>a op b</c> for the operators Go has for integers
  /// alone, whose operands may be joined in any order; of the others only <c>x op a</c>.
  /// </summary>
  private static GoExpr? Rest(GoBinary value, string place) {
    if (GoSyntaxRewriter.Shape(value.Left) == place)
      return value.Right;

    return value.Op is "^" or "|" or "&" && value.Left is GoBinary inner && inner.Op == value.Op && Rest(inner, place) is { } rest ? value with { Left = rest } : null;
  }

  private static bool IsEvaluatedOnce(GoExpr place) => GoSyntaxRewriter.DescendantsAndSelf(place).All(node => node switch {
    GoCall { Callee: GoIdent { Name: var name } } => _pure.Contains(name) || _conversions.Any(conversion => name.StartsWith(conversion, StringComparison.Ordinal)),
    GoCall => false,
    _ => true
  });

}
