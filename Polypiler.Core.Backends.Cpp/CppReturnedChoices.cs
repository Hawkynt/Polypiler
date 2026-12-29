using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// A returned choice of containers (#3532), <c>return c ? result : part;</c>, as an <c>if</c> with two returns. C++
/// moves a variable that is returned and copies one that is a value of a choice, which is a second name of it.
/// </summary>
internal static class CppReturnedChoices {

  /// <summary>The module with its returned choices split where one of the values is a variable.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module; a function without such a choice is the same one.</returns>
  public static IrModule Split(IrModule module) => !module.Functions.Any(Returns) ? module
    : module with { Functions = [.. module.Functions.Select(function => Returns(function) ? function with { Body = Split(function.Body) } : function)] };

  private static bool Returns(IrFunction function) => CppInPlace.Statements(function.Body).Any(statement => statement is IrReturn { Value: { } value } && IsSplit(value));

  private static bool IsSplit(IrExpr value) => value is IrConditional && CppForm.IsContainer(value.Type) && HasVariable(value);

  private static bool HasVariable(IrExpr value) => value is IrConditional choice ? HasVariable(choice.WhenTrue) || HasVariable(choice.WhenFalse) : value is IrLocalRef;

  private static IrBlock Split(IrBlock block) => block with { Statements = [.. block.Statements.SelectMany(Split)] };

  private static IEnumerable<IrStmt> Split(IrStmt statement) => statement switch {
    IrBlock block => [Split(block)],
    IrReturn { Value: IrConditional choice } given when IsSplit(choice) => [
      new IrIf(choice.Condition, new([.. Split(given with { Value = choice.WhenTrue })]), null) { Origins = given.Origins },
      .. Split(given with { Value = choice.WhenFalse })
    ],
    _ => IrTree.Blocks(statement) is { Count: > 0 } blocks ? [IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(Split)])] : [statement]
  };

}
