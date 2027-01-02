using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Variables of the finished tree that nothing reads (#4513). The writer leaves out what the IR does not read, but not
/// every read of the IR is one of Go: a statement that only names a variable is none, and neither is what stood behind
/// a panic. Go refuses the variable then, "declared and not used", so its declaration and its assignments go, and what
/// only they read goes as well. A value that may do something is still evaluated, <c>_ = f()</c>.
/// </summary>
public static class GoUnreadVariables {

  /// <summary>A package without such variables.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    return tree with { Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function ? Read(function) : declaration)] };
  }

  private static GoFuncDecl Read(GoFuncDecl function) {
    while (Unread(function) is { Count: > 0 } unread)
      function = function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, statements => [.. statements.SelectMany(statement => Without(statement, unread))]) };

    return function;
  }

  /// <summary>The variables a function declares once, in statements of blocks, and only assigns there.</summary>
  private static HashSet<string> Unread(GoFuncDecl function) {
    var nodes = GoSyntaxRewriter.DescendantsAndSelf(function).ToList();
    var statements = nodes.SelectMany(node => node switch { GoBlock block => block.Statements, GoCaseClause clause => clause.Body, _ => [] }).ToList();
    var declared = statements.SelectMany(statement => statement switch {
      GoVarStmt { Spec.Names: [var name] } => [name],
      GoAssign { Op: ":=" } assignment => Assigned(assignment),
      _ => []
    }).ToHashSet(StringComparer.Ordinal);
    if (declared.Count == 0)
      return declared;

    var uses = nodes.OfType<GoIdent>().CountBy(name => name.Name).ToDictionary(StringComparer.Ordinal);
    foreach (var name in statements.OfType<GoAssign>().Where(assignment => assignment.Op is "=" or ":=").SelectMany(Assigned))
      --uses[name];

    var declarations = GoSyntaxRewriter.Declared(function).CountBy(name => name).ToDictionary(StringComparer.Ordinal);
    declared.RemoveWhere(name => name == "_" || uses.GetValueOrDefault(name) > 0 || declarations[name] > 1);
    return declared;
  }

  /// <summary>The variables an assignment gives a value as a whole.</summary>
  private static IEnumerable<string> Assigned(GoAssign assignment) => assignment.Left.OfType<GoIdent>().Select(name => name.Name);

  private static IEnumerable<GoStmt> Without(GoStmt statement, HashSet<string> unread) {
    switch (statement) {
      case GoVarStmt { Spec: { Names: [var name], Values: var values } } when unread.Contains(name):
        return values.Count == 0 || IsIdle(values[0]) ? [] : [new GoAssign([new GoIdent("_")], "=", values) { Leading = statement.Leading }];
      case GoAssign { Op: "=" or ":=" } assignment when Assigned(assignment).Any(unread.Contains):
        if (assignment is { Left.Count: 1, Right: [var only] } && IsIdle(only))
          return [];

        GoExpr[] left = [.. assignment.Left.Select(place => place is GoIdent name && unread.Contains(name.Name) ? new GoIdent("_") : place)];
        return [assignment with { Left = left, Op = left.All(place => place is GoIdent { Name: "_" }) ? "=" : assignment.Op }];
      default:
        return [statement];
    }
  }

  /// <summary>Whether nobody can tell that a value is not evaluated.</summary>
  private static bool IsIdle(GoExpr value) => GoStoredValues.IsPure(value) && !GoStoredValues.MayTrap(value);

}
