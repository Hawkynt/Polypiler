using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Variables declared where they get their value (#3949): the writer declares what the IR only binds at the top of the
/// function, <c>var t *string</c>, and <c>t = a.Name</c> follows further down. Where that assignment is the first
/// statement to name the variable and stands among the same statements, it is the declaration, <c>t := a.Name</c>.
/// </summary>
public static class GoLateDeclarations {

  /// <summary>A package with such declarations joined.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    return tree with {
      Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function
        ? function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, Joined) }
        : declaration)]
    };
  }

  private static IReadOnlyList<GoStmt> Joined(IReadOnlyList<GoStmt> statements) {
    var output = statements.ToList();
    // From the last to the first: what is taken out leaves the places in front as they are.
    for (var at = output.Count - 1; at >= 0; --at) {
      if (output[at] is not GoVarStmt { Spec: { Names: [var name], Values.Count: 0 }, Leading: { BlankLines: 0, Comments.Count: 0 } })
        continue;

      var first = output.FindIndex(at + 1, statement => GoSyntaxRewriter.Names(statement).Contains(name));
      if (first < 0 || output[first] is not GoAssign { Op: "=", GivesType: true, Left: [GoIdent target], Right: [var value] } assignment || target.Name != name || GoSyntaxRewriter.Names(value).Contains(name))
        continue;

      output[first] = assignment with { Op = ":=" };
      output.RemoveAt(at);
    }

    return output;
  }

}
