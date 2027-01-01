using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// A choice between a value and what it equals (#3972): <c>test.Uri || ""</c> gives the string in both arms, so
/// <c>if test.Uri != "" { uri = test.Uri } else { uri = "" }</c> is <c>uri = test.Uri</c>, and
/// <c>if t != nil { return t }</c> in front of <c>return nil</c> is <c>return t</c>.
/// </summary>
public static class GoOwnValues {

  /// <summary>A package without choices whose arms are one value.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    return tree with {
      Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function
        ? function with { Body = Own(function.Body, function.Signature) }
        : declaration)]
    };
  }

  private static GoBlock Own(GoBlock body, GoFuncType signature) {
    // A nil pointer is no nil once an interface holds it, so the type of the result has to hold nil itself.
    var holdsNil = signature.Results is [{ FieldType: GoStar or GoArrayType { Length: null } or GoMapType or GoFuncType }];
    return (GoBlock)GoSyntaxRewriter.Replace(body, expression => expression is GoFuncLit literal ? literal with { Body = Own(literal.Body, literal.Signature) } : null, statements => Own(statements, holdsNil));
  }

  private static IReadOnlyList<GoStmt> Own(IReadOnlyList<GoStmt> statements, bool holdsNil) {
    var output = statements.Select(statement => Set(statement) ?? statement).ToList();
    for (var at = output.Count - 1; at >= 0; --at) {
      if (output[at] is not GoIf { Init: null, Then.Statements: [GoReturn { Results: [var then], Leading.IsNone: true }] } choice)
        continue;

      var (otherwise, length) = choice.Else switch {
        null when at + 1 < output.Count && output[at + 1] is GoReturn { Results: [var next], Leading.IsNone: true } => (next, 2),
        GoBlockStmt { Body.Statements: [GoReturn { Results: [var last], Leading.IsNone: true }] } => (last, 1),
        _ => (null, 0)
      };
      if (otherwise is null || Same(choice.Condition, then, otherwise) is not { } same || same.IsNull && !holdsNil)
        continue;

      output.RemoveRange(at, length);
      output.Insert(at, new GoReturn([same.Value]) { Leading = choice.Leading });
      if (same.Value is GoIdent { Name: var name })
        at = Folded(output, at, name);
    }

    return output;
  }

  /// <summary>Returns the value itself where the variable it was just put into has no other use; the place of the return.</summary>
  private static int Folded(List<GoStmt> output, int at, string name) {
    if (at == 0 || !output[at].Leading.IsNone || output[at - 1] is not GoAssign { Left: [GoIdent { Name: var set }], Right: [var value] } given || set != name || GoSyntaxRewriter.Names(value).Contains(name))
      return at;

    var declared = given switch {
      { Op: ":=" } => at - 1,
      { Op: "=", GivesType: true } => output.FindIndex(statement => statement is GoVarStmt { Leading.IsNone: true, Spec: { Names: [var only], Values.Count: 0 } } && only == name),
      _ => -1
    };
    if (declared < 0 || output.Where((_, index) => index < at - 1 && index != declared || index > at).SelectMany(GoSyntaxRewriter.Names).Contains(name))
      return at;

    output[at] = new GoReturn([value]) { Leading = given.Leading };
    output.RemoveAt(at - 1);
    if (declared == at - 1)
      return at - 1;

    output.RemoveAt(declared);
    return at - 2;
  }

  /// <summary>The assignment an <c>if</c> comes to, the <c>if</c> with such an <c>else</c> as that assignment, or <see langword="null"/>.</summary>
  private static GoStmt? Set(GoStmt statement) {
    if (statement is not GoIf { Else: { } otherwise } choice)
      return null;

    if (choice is { Init: null, Then.Statements: [GoAssign { Op: "=", Left: [var target], Right: [var then], Leading.IsNone: true } first] }
      && otherwise is GoBlockStmt { Body.Statements: [GoAssign { Op: "=", Left: [var other], Right: [var last], Leading.IsNone: true } second] }
      && IsPath(target) && Shape(target) == Shape(other) && Same(choice.Condition, then, last) is { } same && Shape(target) != Shape(same.Value)) {
      var assignment = ReferenceEquals(same.Value, then) ? first : second;
      if (!same.IsNull || assignment.GivesType)
        return assignment with { Leading = choice.Leading };
    }

    return otherwise is GoIf && Set(otherwise) is { } inner ? choice with { Else = inner is GoIf ? inner : new GoBlockStmt(new([inner])) } : null;
  }

  /// <summary>The value two arms have in common: one gives what the condition compares, the other the constant it equals there.</summary>
  private static (GoExpr Value, bool IsNull)? Same(GoExpr condition, GoExpr then, GoExpr otherwise) {
    // Not of floats: a negative zero equals zero.
    if (condition is not GoBinary { Op: "==" or "!=", Right: GoInt or GoString or GoIdent { Name: "nil" } } test || !IsPath(test.Left) || test.Left.Type is { IsFloat: true })
      return null;

    var (equal, other) = test.Op == "==" ? (then, otherwise) : (otherwise, then);
    return Shape(equal) == Shape(test.Right) && Shape(other) == Shape(test.Left) ? (other, test.Right is GoIdent) : null;
  }

  /// <summary>Whether an expression is a variable or a field, which is read twice as it is once.</summary>
  private static bool IsPath(GoExpr expression) => expression switch {
    GoIdent { Name: not "_" } => true,
    GoSelector selector => IsPath(selector.Target),
    GoStar star => IsPath(star.Operand),
    _ => false
  };

  private static string Shape(GoExpr expression) => GoSyntaxRewriter.Shape(expression);

}
