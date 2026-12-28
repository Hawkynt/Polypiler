using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Choices that give a variable its value themselves (#3959): a choice inside a value is written as an <c>if</c> whose
/// arms set a temporary, and <c>r = t</c> follows. Where nothing else names the temporary, the arms set <c>r</c>, and a
/// choice that is all of an arm goes on as <c>else if</c>.
/// </summary>
public static class GoHandedValues {

  private static readonly HashSet<string> _integers = ["int", "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64"];

  /// <summary>A package without the temporaries between a choice and its variable.</summary>
  /// <param name="tree">The package, helpers and declarations in one file; the helpers stay as they are written.</param>
  /// <returns>The package.</returns>
  public static GoFile Run(GoFile tree) {
    ArgumentNullException.ThrowIfNull(tree);
    return tree with {
      Declarations = [.. tree.Declarations.Select(declaration => declaration is GoFuncDecl { IsHelper: false } function
        ? function with { Body = (GoBlock)GoSyntaxRewriter.Replace(function.Body, _ => null, Handed) }
        : declaration)]
    };
  }

  private static IReadOnlyList<GoStmt> Handed(IReadOnlyList<GoStmt> statements) {
    var output = statements.ToList();
    for (var at = output.Count - 2; at > 0; --at) {
      if (output[at] is not GoIf written || output[at + 1] is not GoAssign { Op: "=" or ":=", Left: [GoIdent { Name: not "_" } target], Right: [GoIdent { Name: var name }] } taken
        || taken is { Op: "=", GivesType: false } || !taken.Leading.IsNone)
        continue;

      var declared = output.FindIndex(statement => statement is GoVarStmt { Spec.Names: [var only] } && only == name && statement.Leading.IsNone);
      if (declared < 0 || declared > at || output[declared] is not GoVarStmt { Spec: var spec } || Held(spec) is var held && held is null && spec.Values.Count > 0 || output.Where((_, index) => index != at && index != at + 1).SelectMany(GoSyntaxRewriter.Names).Contains(name))
        continue;

      // The arms may name the variable only as what it was before, so a new one of the name must not be there at all.
      if (GoSyntaxRewriter.Declared(written).Contains(target.Name) || taken.Op == ":=" && GoSyntaxRewriter.Names(written).Contains(target.Name))
        continue;

      IReadOnlyList<GoStmt> joined;
      if (taken.Op == ":=")
        joined = [new GoVarStmt(spec with { Names = [target.Name] }), (GoStmt)GoSyntaxRewriter.Replace(written, expression => expression is GoIdent { Name: var other } && other == name ? target : null)];
      else {
        var choice = held is null ? written : Completed(written, name, held);
        var set = 0;
        if (Given(choice, name, target, ref set) is not { } given || GoSyntaxRewriter.Names(choice).Count(other => other == name) != set)
          continue;

        joined = [given];
      }

      output.RemoveRange(at, 2);
      output.InsertRange(at, joined);
      output.RemoveAt(declared);
      // The list lost up to two statements: at its end the next place lies further in front.
      at = Math.Min(at, output.Count - 1);
    }

    return [.. output.Select(Chained)];
  }

  /// <summary>The constant a variable is declared with, or <see langword="null"/> where it is another value or a zero without a literal known here.</summary>
  private static GoExpr? Held(GoValueSpec spec) => spec switch {
    { Values: [GoInt or GoFloat or GoString or GoUnary { Operand: GoInt or GoFloat } or GoIdent { Name: "true" or "false" or "nil" }] } => spec.Values[0],
    { Values.Count: > 0 } => null,
    { SpecType: GoIdent type } when _integers.Contains(type.Name) => new GoInt(0),
    { SpecType: GoIdent { Name: "float32" or "float64" } } => new GoFloat("0.0"),
    { SpecType: GoIdent { Name: "string" } } => new GoString(""),
    { SpecType: GoIdent { Name: "bool" } } => new GoIdent("false"),
    { SpecType: GoStar } => new GoIdent("nil"),
    _ => null
  };

  /// <summary>An <c>if</c> with the arm that keeps what the variable is declared with written out.</summary>
  private static GoIf Completed(GoIf choice, string name, GoExpr held) => choice.Else switch {
    null => choice with { Else = new GoBlockStmt(new([new GoAssign([new GoIdent(name)], "=", [held])])) },
    GoIf inner => choice with { Else = Completed(inner, name, held) },
    _ => choice
  };

  /// <summary>An <c>if</c> whose last arm is one more <c>if</c> goes on with it.</summary>
  private static GoStmt Chained(GoStmt statement) => statement is GoIf { Else: { } otherwise } choice
    ? choice with { Else = otherwise is GoBlockStmt { Body.Statements: [GoIf { Leading.IsNone: true } inner] } ? inner : Chained(otherwise) }
    : statement;

  /// <summary>A statement at the end of an arm with the variable in the place of the temporary, or <see langword="null"/> where a way through it neither sets it last nor leaves.</summary>
  private static GoStmt? Given(GoStmt statement, string name, GoIdent target, ref int written) {
    switch (statement) {
      case GoAssign { Op: "=", Left: [GoIdent { Name: var set }] } assignment when set == name:
        ++written;
        return assignment with { Left = [target] };
      case GoBlockStmt block:
        return Given(block.Body, name, target, ref written) is { } body ? block with { Body = body } : null;
      case GoIf { Else: { } otherwise } choice:
        return Given(choice.Then, name, target, ref written) is { } then && Given(otherwise, name, target, ref written) is { } other ? choice with { Then = then, Else = other } : null;
      default:
        return GoOutdentedElse.Leaves(statement) ? statement : null;
    }
  }

  private static GoBlock? Given(GoBlock block, string name, GoIdent target, ref int written)
    => block.Statements.Count > 0 && Given(block.Statements[^1], name, target, ref written) is { } last ? new([.. block.Statements.SkipLast(1), last]) : null;

}
