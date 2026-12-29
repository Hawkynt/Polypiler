using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// What follows an arm that leaves, outdented (#3961): <c>if c { return x } else { … }</c> is <c>if c { return x }</c> and
/// the statements of the <c>else</c> behind it, as Go is written, where no name they declare is one of the block around.
/// </summary>
public static class GoOutdentedElse {

  /// <summary>A package without an <c>else</c> behind an arm that leaves.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    return tree with {
      Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function
        ? function with { Body = Outdented(function.Body, function.Receiver is { } receiver ? [receiver, function.Signature] : [function.Signature]) }
        : declaration)]
    };
  }

  /// <summary>Whether a statement is a return, a panic or a jump, or an <c>if</c> or a block that ends in one on every way.</summary>
  /// <param name="statement">The statement.</param>
  /// <returns>Whether what stands behind it is never reached from it.</returns>
  internal static bool Leaves(GoStmt statement) => statement switch {
    GoReturn or GoBranch or GoExprStmt { Expression: GoCall { Callee: GoIdent { Name: "panic" } } } => true,
    GoBlockStmt block => Leaves(block.Body),
    GoIf { Else: { } otherwise } choice => Leaves(choice.Then) && Leaves(otherwise),
    _ => false
  };

  private static bool Leaves(GoBlock block) => block.Statements.Count > 0 && Leaves(block.Statements[^1]);

  /// <summary>The body of a function; the names of its signature are in the scope of its statements, a closure in it has a signature of its own.</summary>
  private static GoBlock Outdented(GoBlock body, IEnumerable<GoNode> signature) {
    var names = signature.SelectMany(GoSyntaxRewriter.DescendantsAndSelf).OfType<GoField>().SelectMany(field => field.Names).ToHashSet();
    return new(Outdented([.. body.Statements.Select(statement => (GoStmt)GoSyntaxRewriter.Replace(statement, Closure, inner => Outdented(inner, new HashSet<string>())))], names));
  }

  private static GoExpr? Closure(GoExpr expression) => expression is GoFuncLit literal ? literal with { Body = Outdented(literal.Body, [literal.Signature]) } : null;

  private static IReadOnlyList<GoStmt> Outdented(IReadOnlyList<GoStmt> statements, IReadOnlySet<string> names) {
    var output = statements.ToList();
    for (var at = 0; at < output.Count; ++at) {
      if (output[at] is not GoIf { Else: { } otherwise } choice || !Leaves(choice.Then))
        continue;

      IReadOnlyList<GoStmt> rest = otherwise is GoBlockStmt block ? block.Body.Statements : [otherwise];
      if (choice.Init is { } first && GoSyntaxRewriter.Declared(first).Intersect(rest.SelectMany(GoSyntaxRewriter.Names)).Any())
        continue;

      var declared = rest.SelectMany(Scope).ToHashSet();
      if (declared.Overlaps(names) || declared.Overlaps(output.SelectMany(Scope)) || declared.Overlaps(output.Skip(at + 1).SelectMany(GoSyntaxRewriter.Names)))
        continue;

      output[at] = choice with { Else = null };
      output.InsertRange(at + 1, rest);
    }

    return output;
  }

  /// <summary>The names a statement declares in the block it stands in.</summary>
  private static IEnumerable<string> Scope(GoStmt statement) => statement is GoVarStmt or GoAssign ? GoSyntaxRewriter.Declared(statement, false) : [];

}
