using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// A variable given its own value, also as the branch of a condition that is a constant - the default of a value that is
/// never undefined, <c>value = value !== undefined ? value : 0</c> of OpCodes.CreateArray (#2897): the store changes
/// nothing, and kept it makes the variable mutable and is the self-assignment clippy and rustc report once the condition
/// is folded. It goes, and with it the need to rebind a parameter as <c>let mut</c>.
/// </summary>
internal static class SelfAssignments {

  /// <summary>The module without stores of a variable's own value.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var changed = false;
    var functions = module.Functions.Select(function => {
      var body = Block(function.Body);
      if (ReferenceEquals(body, function.Body))
        return function;

      changed = true;
      return function with { Body = body };
    }).ToList();
    return changed ? module with { Functions = functions } : module;
  }

  /// <summary>A block without such stores, in it and in the blocks of its statements; the block itself where it has none.</summary>
  private static IrBlock Block(IrBlock block) {
    var statements = new List<IrStmt>(block.Statements.Count);
    var changed = false;
    foreach (var statement in block.Statements) {
      if (statement is IrAssign { Local: var local, Value: var value } && Chosen(value) is IrLocalRef { Local: var same } && ReferenceEquals(same, local)) {
        changed = true;
        continue;
      }

      var blocks = IrTree.Blocks(statement);
      var inner = statement is IrBlock nested ? [Block(nested)] : blocks.Select(Block).ToList();
      if (inner.Where((rewritten, index) => !ReferenceEquals(rewritten, blocks[index])).Any()) {
        changed = true;
        statements.Add(statement is IrBlock ? inner[0] : IrTree.With(statement, IrTree.Expressions(statement), inner));
      } else {
        statements.Add(statement);
      }
    }

    return changed ? block with { Statements = statements } : block;
  }

  /// <summary>The value an expression gives: the branch a constant condition takes, through every such condition.</summary>
  private static IrExpr Chosen(IrExpr value) {
    while (value is IrConditional choice && Constant(choice.Condition) is { } taken)
      value = taken ? choice.WhenTrue : choice.WhenFalse;
    return value;
  }

  /// <summary>A condition that is a constant: <c>true</c>, <c>false</c>, also negated, as <c>!false</c> the test of a value that is never undefined is; otherwise <see langword="null"/>.</summary>
  private static bool? Constant(IrExpr condition) => condition switch {
    IrConst { Type.Kind: IrTypeKind.Bool, Value: var value } => value != 0,
    IrUnary { Op: IrUnaryOp.LogicalNot, Operand: var operand } => !Constant(operand),
    _ => null
  };
}
