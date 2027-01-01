using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Arms that keep a variable (#4483): behind <see cref="GoHandedValues"/> an arm of <c>r = n switch { 3 => 6, _ => r }</c>
/// is <c>r = r</c>, which changes nothing and which <c>go vet</c> reports. The arm goes.
/// </summary>
public static class GoIdleAssignments {

  /// <summary>A package without variables that get themselves.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    return tree with { Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function ? Kept(function) : declaration)] };
  }

  private static GoFuncDecl Kept(GoFuncDecl function) {
    var nodes = GoSyntaxRewriter.DescendantsAndSelf(function).ToList();
    var idle = nodes.OfType<GoAssign>().Where(IsIdle).ToList();
    if (idle.Count == 0)
      return function;

    // To Go the assignment was a use: a variable without another one gets one it can stay with.
    var written = nodes.OfType<GoAssign>().Where(assignment => assignment.Op is "=" or ":=").SelectMany(assignment => assignment.Left).OfType<GoIdent>().Concat(idle.Select(assignment => (GoIdent)assignment.Right[0]));
    var others = nodes.OfType<GoIdent>().CountBy(name => name.Name).ToDictionary();
    foreach (var name in written)
      --others[name.Name];

    var declared = GoSyntaxRewriter.Declared(function).CountBy(name => name).ToDictionary();
    bool IsUsed(string name) => others[name] > 0 && declared.GetValueOrDefault(name) <= 1;
    return function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, statements => [.. statements.SelectMany(Without)]) };

    IEnumerable<GoStmt> Without(GoStmt statement) => statement switch {
      GoAssign assignment when IsIdle(assignment) => IsUsed(((GoIdent)assignment.Right[0]).Name) ? [] : [assignment with { Left = [new GoIdent("_")] }],
      GoIf choice => [Plain(choice)],
      _ => [statement]
    };
  }

  private static bool IsIdle(GoAssign assignment) => assignment is { Op: "=", Left: [GoIdent { Name: var target }], Right: [GoIdent { Name: var value }], Leading.IsNone: true } && target == value;

  /// <summary>A choice without an empty <c>else</c>; an empty first arm is a matter of <see cref="GoPlainConditions"/>.</summary>
  private static GoIf Plain(GoIf choice) => choice.Else switch {
    GoIf next => choice with { Else = Plain(next) },
    GoBlockStmt { Leading.IsNone: true, Body.Statements.Count: 0 } => choice with { Else = null },
    _ => choice
  };

}
