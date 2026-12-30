using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// An element appended to a list behind a pointer names the list itself (#3975): <c>*h.Nodes = append(*h.Nodes, x)</c> for
/// <c>t := h.Nodes</c> and <c>*t = append(*t, x)</c>, where nothing else reads <c>t</c> and nothing in between could tell.
/// </summary>
public static class GoHeldPlaces {

  private static readonly HashSet<string> _plain = ["len", "cap", "string", "bool", "int", "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "float32", "float64"];

  /// <summary>A package without variables that hold a list for one append.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    return tree with {
      Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function
        ? function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, Named) }
        : declaration)]
    };
  }

  private static IReadOnlyList<GoStmt> Named(IReadOnlyList<GoStmt> statements) {
    var output = statements.ToList();
    for (var at = output.Count - 2; at >= 0; --at) {
      if (output[at] is not GoAssign { Op: ":=", Left: [GoIdent { Name: var name }], Right: [var place] } held || !IsPlace(place)
        || output[at + 1] is not GoAssign { Op: "=", Left: [GoStar { Operand: GoIdent { Name: var written } }], Right: [GoCall { Callee: GoIdent { Name: "append" }, Arguments: var arguments }], Leading.IsNone: true } append
        || written != name || arguments is not [GoStar { Operand: GoIdent { Name: var read } }, ..] || read != name || !arguments.Skip(1).All(value => IsQuiet(value, place is GoIdent)) || output.Skip(at + 2).SelectMany(GoSyntaxRewriter.Names).Contains(name))
        continue;

      output[at] = (GoStmt)GoSyntaxRewriter.Replace(append, expression => expression is GoIdent { Name: var other } && other == name ? place : null) with { Leading = held.Leading };
      output.RemoveAt(at + 1);
    }

    return output;
  }

  private static bool IsPlace(GoExpr expression) => expression is GoIdent || expression is GoSelector { Target: var target } && IsPlace(target);

  /// <summary>Whether a value writes nothing, and, where reading the place could panic, has no other panic that could come first.</summary>
  private static bool IsQuiet(GoExpr value, bool isVariable) => GoSyntaxRewriter.DescendantsAndSelf(value).All(node => node switch {
    GoCall call => call.Callee is GoIdent { Name: var callee } && _plain.Contains(callee),
    GoFuncLit => false,
    GoIndex or GoSliceExpr or GoTypeAssert or GoBinary { Op: "/" or "%" or "<<" or ">>" } => isVariable,
    _ => true
  });

}
