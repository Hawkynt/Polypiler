using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VBScript.Parsing;

namespace Polypiler.Core.Frontends.VBScript.Lowering;

/// <summary>
/// The <c>ReDim</c> of a fixed array as cscript runs it (#1725): an array whose <c>Dim</c> gave it a size
/// cannot be resized, and VBScript 5.8 stops there with runtime error 10, "This array is fixed or
/// temporarily locked", which <c>On Error Resume Next</c> catches and after which the array keeps its
/// size. Such a <c>ReDim</c>, with or without <c>Preserve</c>, becomes the <c>Err.Raise</c> of that error
/// at that statement; the variables of the statement before the fixed one are resized, those after it
/// are not reached. Only the declaration the name resolves to decides: a local <c>Dim</c> or a
/// parameter hides a field or a variable of the module, and a field hides a variable of the module.
/// </summary>
internal static class VBScriptFixedArrays {

  /// <summary>The source cscript gives the errors of its runtime, which <c>Err.Source</c> reads.</summary>
  private const string RuntimeSource = "Microsoft VBScript runtime error";

  /// <summary>The program with every <c>ReDim</c> of a fixed array the raise of runtime error 10.</summary>
  /// <param name="program">The parsed program.</param>
  /// <returns>The program, the same instance where it resizes no fixed array.</returns>
  public static VbsProgram Rewritten(VbsProgram program) {
    var module = Scope(new HashSet<string>(StringComparer.OrdinalIgnoreCase), program.TopLevelStatements.OfType<VbsDimDecl>(), []);
    return program with { TopLevelStatements = [.. program.TopLevelStatements.Select(statement => Declaration(statement, module))] };
  }

  /// <summary>The fixed arrays seen inside a scope: those of the enclosing one, less every name the scope declares, and the ones it fixes.</summary>
  private static HashSet<string> Scope(HashSet<string> enclosing, IEnumerable<VbsDimDecl> declarations, IEnumerable<string> parameters) {
    var variables = declarations.SelectMany(declaration => declaration.Variables).ToList();
    var scope = new HashSet<string>(enclosing, StringComparer.OrdinalIgnoreCase);
    scope.ExceptWith(variables.Select(variable => variable.Name).Concat(parameters));
    scope.UnionWith(variables.Where(variable => variable.UpperBounds.Count > 0).Select(variable => variable.Name));
    return scope;
  }

  private static VbsStmt Declaration(VbsStmt statement, HashSet<string> module) => statement switch {
    VbsProcedureDecl procedure => Procedure(procedure, module),
    VbsClassDecl type => Class(type, module),
    _ => Statements([statement], module).Single()
  };

  private static VbsClassDecl Class(VbsClassDecl type, HashSet<string> module) {
    var fields = Scope(module, type.Fields, []);
    return type with { Members = [.. type.Members.Select(member => Procedure(member, fields))] };
  }

  private static VbsProcedureDecl Procedure(VbsProcedureDecl procedure, HashSet<string> enclosing) {
    // A Dim anywhere in a procedure declares its name for all of it.
    var scope = Scope(enclosing, All(procedure.Body).OfType<VbsDimDecl>(), procedure.Parameters.Select(parameter => parameter.Name));
    return procedure with { Body = Statements(procedure.Body, scope) };
  }

  /// <summary>Every statement of a body, those of its blocks included.</summary>
  private static IEnumerable<VbsStmt> All(IEnumerable<VbsStmt> body) => body.SelectMany(statement => Blocks(statement).SelectMany(All).Prepend(statement));

  private static IEnumerable<IReadOnlyList<VbsStmt>> Blocks(VbsStmt statement) => statement switch {
    VbsIfStmt conditional => [conditional.ThenBody, .. conditional.ElseIfs.Select(branch => branch.Body), .. Optional(conditional.ElseBody)],
    VbsSelectStmt choice => [.. choice.Cases.Select(section => section.Body), .. Optional(choice.ElseBody)],
    VbsForStmt loop => [loop.Body],
    VbsForEachStmt loop => [loop.Body],
    VbsDoLoopStmt loop => [loop.Body],
    VbsWithStmt block => [block.Body],
    _ => []
  };

  private static IEnumerable<IReadOnlyList<VbsStmt>> Optional(IReadOnlyList<VbsStmt>? block) => block is null ? [] : [block];

  private static List<VbsStmt> Statements(IReadOnlyList<VbsStmt> statements, HashSet<string> scope) => [.. statements.SelectMany(statement => Statement(statement, scope))];

  private static IEnumerable<VbsStmt> Statement(VbsStmt statement, HashSet<string> scope) => statement switch {
    VbsReDimStmt redim => ReDim(redim, scope),
    VbsIfStmt conditional => [conditional with {
      ThenBody = Statements(conditional.ThenBody, scope),
      ElseIfs = [.. conditional.ElseIfs.Select(branch => branch with { Body = Statements(branch.Body, scope) })],
      ElseBody = conditional.ElseBody is null ? null : Statements(conditional.ElseBody, scope)
    }],
    VbsSelectStmt choice => [choice with {
      Cases = [.. choice.Cases.Select(section => section with { Body = Statements(section.Body, scope) })],
      ElseBody = choice.ElseBody is null ? null : Statements(choice.ElseBody, scope)
    }],
    VbsForStmt loop => [loop with { Body = Statements(loop.Body, scope) }],
    VbsForEachStmt loop => [loop with { Body = Statements(loop.Body, scope) }],
    VbsDoLoopStmt loop => [loop with { Body = Statements(loop.Body, scope) }],
    VbsWithStmt block => [block with { Body = Statements(block.Body, scope) }],
    _ => [statement]
  };

  /// <summary>A <c>ReDim</c>: the variables before the first fixed one resized, then the raise of error 10 for it.</summary>
  private static IEnumerable<VbsStmt> ReDim(VbsReDimStmt redim, HashSet<string> scope) {
    var index = redim.Variables.ToList().FindIndex(variable => scope.Contains(variable.Name));
    if (index < 0)
      return [redim];

    var fixedOne = redim.Variables[index];
    var raise = new VbsCallStmt(
      new VbsMemberExpr(new VbsIdentExpr("Err", fixedOne.Line, fixedOne.Column), "Raise", fixedOne.Line, fixedOne.Column),
      [
        new VbsIntLit(10, fixedOne.Line, fixedOne.Column),
        new VbsStringLit(RuntimeSource, fixedOne.Line, fixedOne.Column),
        new VbsStringLit("This array is fixed or temporarily locked", fixedOne.Line, fixedOne.Column)
      ],
      redim.Line, redim.Column);
    return index == 0 ? [raise] : [redim with { Variables = [.. redim.Variables.Take(index)] }, raise];
  }

}
