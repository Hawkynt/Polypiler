using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Variables declared where they get their value (#3949) and in the block that uses them (#3960): the writer declares what
/// the IR only binds at the top of the function, <c>var t *string</c>, and <c>t = a.Name</c> follows further down. The
/// first assignment is the declaration, <c>t := a.Name</c>, where it stands among the same statements or in the one
/// block that names the variable; any other first use has the declaration right in front.
/// </summary>
public static class GoLateDeclarations {

  /// <summary>A package with such declarations joined.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    return tree with {
      // Go lets no goto jump over a declaration.
      Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function && !GoSyntaxRewriter.DescendantsAndSelf(function.Body).Any(node => node is GoBranch { Keyword: "goto" })
        ? function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, Joined) }
        : declaration)]
    };
  }

  private static IReadOnlyList<GoStmt> Joined(IReadOnlyList<GoStmt> statements) {
    var output = statements.ToList();
    // From the last to the first: what is taken out leaves the places in front as they are.
    for (var at = output.Count - 1; at >= 0; --at) {
      if (output[at] is not GoVarStmt { Spec: { Names: [_], Values.Count: 0 } } variable || !variable.Leading.IsNone)
        continue;

      var rest = output.Skip(at + 1).ToList();
      if (Declared(rest, variable, false) is not { } declared)
        continue;

      output.RemoveRange(at, output.Count - at);
      output.AddRange(declared);
    }

    return output;
  }

  /// <summary>Statements that declare a variable themselves, or <see langword="null"/> where they do not name it or, in a loop, a pass may read what one before it wrote.</summary>
  private static IReadOnlyList<GoStmt>? Declared(IReadOnlyList<GoStmt> statements, GoVarStmt variable, bool inLoop) {
    var name = variable.Spec.Names[0];
    var users = Enumerable.Range(0, statements.Count).Where(index => Names(statements[index], name)).Take(2).ToList();
    if (users.Count == 0)
      return null;

    var first = users[0];
    if (statements[first] is GoAssign { Op: "=", Left: [GoIdent target], Right: [var value] } assignment && target.Name == name && !Names(value, name))
      return With(assignment.GivesType ? assignment with { Op = ":=" } : new GoVarStmt(variable.Spec with { Values = [value] }) { Leading = assignment.Leading });

    if (users.Count == 1 && Inside(statements[first], variable, inLoop) is { } inner)
      return With(inner);

    if (inLoop)
      return null;

    // In front of the declarations that stand there already, which came behind it before.
    while (first > 0 && statements[first - 1] is GoVarStmt { Spec.Values.Count: 0 })
      --first;

    return [.. statements.Take(first), variable, .. statements.Skip(first)];

    IReadOnlyList<GoStmt> With(GoStmt statement) => [.. statements.Take(first), statement, .. statements.Skip(first + 1)];
  }

  /// <summary>A statement whose one inner block that names a variable declares it, or <see langword="null"/> where another part names it too.</summary>
  private static GoStmt? Inside(GoStmt statement, GoVarStmt variable, bool inLoop) {
    var name = variable.Spec.Names[0];
    // Another variable of the name, or one that hides the type of this.
    if (GoSyntaxRewriter.Declared(statement).Intersect([name, .. GoSyntaxRewriter.Names(variable.Spec)]).Any())
      return null;

    // The one part that names it: every other is left as it is, so none of them may.
    if (GoSyntaxRewriter.Children(statement).Where(child => Names(child, name)).Take(2).ToList() is not [var part])
      return null;

    return statement switch {
      GoBlockStmt block => Block(block.Body, inLoop) is { } body ? block with { Body = body } : null,
      GoIf choice when part == choice.Then => Block(choice.Then, inLoop) is { } then ? choice with { Then = then } : null,
      GoIf choice when part == choice.Else => Inside(choice.Else!, variable, inLoop) is { } otherwise ? choice with { Else = otherwise } : null,
      GoFor loop when part == loop.Body && !Outlives(loop.Body) => Block(loop.Body, true) is { } body ? loop with { Body = body } : null,
      GoRange loop when part == loop.Body && !Outlives(loop.Body) => Block(loop.Body, true) is { } body ? loop with { Body = body } : null,
      GoSwitch choice when part is GoCaseClause clause && !(clause.Values ?? []).Any(value => Names(value, name)) => Declared(clause.Body, variable, inLoop) is { } body
        ? choice with { Clauses = [.. choice.Clauses.Select(other => other == clause ? clause with { Body = body } : other)] }
        : null,
      GoLabeled labeled => Inside(labeled.Statement, variable, inLoop) is { } labelled ? labeled with { Statement = labelled } : null,
      _ => null
    };

    GoBlock? Block(GoBlock block, bool loops) => Declared(block.Statements, variable, loops) is { } statements ? new(statements) : null;

    // Every pass has a variable of its own then, which something that keeps a place in it could tell.
    bool Outlives(GoBlock body) => GoSyntaxRewriter.DescendantsAndSelf(body).Any(node => node is GoFuncLit or GoUnary { Op: "&" } && Names(node, name)
      || variable.Spec.SpecType is not (GoArrayType { Length: null } or GoStar or GoIdent { Name: "string" }) && node is GoSliceExpr { Target: var target } && Names(target, name));
  }

  private static bool Names(GoNode node, string name) => GoSyntaxRewriter.Names(node).Contains(name);

}
