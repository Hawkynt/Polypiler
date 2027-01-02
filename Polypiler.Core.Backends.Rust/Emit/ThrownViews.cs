using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// A view a variable is given only where a test lets it, <c>s = a == null ? throw new E() : view(a)</c> (#4920, <c>Unpack</c> of
/// asymmetric/cross.js): the test with the exception is a statement before, <c>if a == null { throw } s = view(a)</c>, in the order
/// the choice has. A choice of two views stays one (#3087).
/// </summary>
internal static class ThrownViews {

  /// <summary>The module with such choices taken apart; the module itself where it has none.</summary>
  public static IrModule Run(IrModule module) {
    var functions = module.Functions.Select(function => Block(function.Body) is var body && ReferenceEquals(body, function.Body) ? function : function with { Body = body }).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static IrBlock Block(IrBlock block) {
    var statements = block.Statements.SelectMany(statement => Apart(Inside(statement))).ToList();
    return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : block with { Statements = statements };
  }

  private static IrStmt Inside(IrStmt statement) {
    if (statement is IrBlock nested)
      return Block(nested);

    var blocks = IrTree.Blocks(statement);
    var inner = blocks.Select(Block).ToList();
    return inner.SequenceEqual(blocks, ReferenceEqualityComparer.Instance) ? statement : IrTree.With(statement, IrTree.Expressions(statement), inner);
  }

  private static IrStmt[] Apart(IrStmt statement) => statement switch {
    IrDeclare { Initializer: IrConditional { Type.IsView: true } choice } declare when Taken(choice) is var (guard, view) => [guard, .. Apart(declare with { Initializer = view })],
    IrAssign { Value: IrConditional { Type.IsView: true } choice } assign when Taken(choice) is var (guard, view) => [guard, .. Apart(assign with { Value = view })],
    _ => [statement]
  };

  /// <summary>The guard that throws, and the view of the other branch; <see langword="null"/> where neither branch throws.</summary>
  private static (IrIf Guard, IrExpr View)? Taken(IrConditional choice) => choice switch {
    { WhenTrue: IrThrowExpression thrown } => (Guard(choice.Condition, thrown), choice.WhenFalse),
    { WhenFalse: IrThrowExpression thrown } => (Guard(new IrUnary(IrUnaryOp.LogicalNot, choice.Condition), thrown), choice.WhenTrue),
    _ => null
  };

  private static IrIf Guard(IrExpr condition, IrThrowExpression thrown) => new(condition, new IrBlock([new IrThrow(thrown.Exception)]), null);

}
