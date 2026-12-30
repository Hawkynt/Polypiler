using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Printing;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// A variable declared with a value that has its type by itself is written without the type (#3974):
/// <c>t := "string"</c> for <c>var t string = "string"</c>. The type stays where Go would give the constant another one.
/// A variable of the package may also have a literal, a <c>make</c> or the call of a function of the package for its
/// value, <c>var items = &amp;[]*Item{}</c> for <c>var items *[]*Item = &amp;[]*Item{}</c> (#4036).
/// </summary>
public static class GoPlainDeclarations {

  /// <summary>A package without such types.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    var functions = tree.Declarations.OfType<GoFuncDecl>().Where(function => function is { Receiver: null, TypeParameters.Count: 0, Signature.Results: [{ Names.Count: <= 1 }] })
      .ToDictionary(function => function.Name, function => function.Signature.Results[0].FieldType, StringComparer.Ordinal);
    return tree with {
      Declarations = [.. tree.Declarations.Select(declaration => declaration switch {
        GoFuncDecl { IsHelper: false } function => function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, statements => [.. statements.Select(Plain)]) },
        GoVarDecl { IsHelper: false, Spec: { Names.Count: 1, SpecType: { } type, Values: [var value] } spec } variable when (Made(value, functions) ?? TypeOf(value)) == GoPrinter.Print(type)
          => variable with { Spec = spec with { SpecType = null } },
        _ => declaration
      })]
    };
  }

  /// <summary>The type of a literal, of what <c>make</c> gives or of the result of a function, or <see langword="null"/> for any other value.</summary>
  private static string? Made(GoExpr value, IReadOnlyDictionary<string, GoExpr> functions) => value switch {
    GoComposite { LiteralType: { } type } => GoPrinter.Print(type),
    GoUnary { Op: "&", Operand: GoComposite { LiteralType: { } type } } => "*" + GoPrinter.Print(type),
    GoCall { Callee: GoIdent { Name: "make" }, Arguments: [var type, ..] } => GoPrinter.Print(type),
    GoCall { Callee: GoIdent { Name: var name } } when functions.TryGetValue(name, out var result) => GoPrinter.Print(result),
    _ => null
  };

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
