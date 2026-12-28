using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// A variable declared with a value that has its type by itself is written without the type (#3974):
/// <c>t := "string"</c> for <c>var t string = "string"</c>. The type stays where Go would give the constant another one.
/// </summary>
public static class GoPlainDeclarations {

  /// <summary>A package without such types.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    return tree with {
      Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function
        ? function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, statements => [.. statements.Select(Plain)]) }
        : declaration)]
    };
  }

  private static GoStmt Plain(GoStmt statement)
    => statement is GoVarStmt { Spec: { Names: [not "_" and var name], SpecType: GoIdent { Name: var type }, Values: [var value] } } && TypeOf(value) == type
      ? new GoAssign([new GoIdent(name)], ":=", [value]) { GivesType = true, Leading = statement.Leading }
      : statement;

  /// <summary>The type Go gives a variable declared with a value, or <see langword="null"/> where the value does not say it here.</summary>
  private static string? TypeOf(GoExpr value) => value switch {
    GoString => "string",
    GoIdent { Name: "true" or "false" } => "bool",
    GoFloat or GoUnary { Op: "-", Operand: GoFloat } or GoCall { Callee: GoSelector { Target: GoIdent { Name: "math" }, Name: "Float64frombits" } } => "float64",
    _ => null
  };

}
