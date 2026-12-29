using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// An element or the length of an array chosen between the fields of objects, <c>(c ? a.k : b.k)[i]</c> (#3556): a branch that
/// borrows the cell of a field drops the borrow at its end (E0716), so what is done to the array moves into the branches,
/// <c>if c { a.k.borrow()[i] } else { b.k.borrow()[i] }</c>. The condition is evaluated before the index and the value either way.
/// </summary>
internal static class ChosenArrays {

  /// <summary>The module with every read, length, step and store of such a choice moved into its branches.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var changed = false;
    var functions = module.Functions.Select(function => {
      var body = Stores(AliasSpecialization.Rewrite(function.Body, Moved, true));
      if (ReferenceEquals(body, function.Body))
        return function;

      changed = true;
      return function with { Body = body };
    }).ToList();
    return changed ? module with { Functions = functions } : module;
  }

  /// <summary>Whether an array is a choice that may give the array of an object's field.</summary>
  private static bool IsChosen(IrExpr array) => array is IrConditional choice && (IsHeld(choice.WhenTrue) || IsHeld(choice.WhenFalse));

  private static bool IsHeld(IrExpr array) => array is IrFieldLoad { Target.Type.IsObject: true } || IsChosen(array);

  private static IrExpr Moved(IrExpr node) => node switch {
    IrArrayLoad { Array: IrConditional choice } load when IsChosen(choice) => Each(choice, array => new IrArrayLoad(array, load.Index)),
    IrArrayLength { Array: IrConditional choice } when IsChosen(choice) => Each(choice, array => new IrArrayLength(array)),
    // The element a step takes was moved into the branches before the step was seen: the step follows it.
    IrStep { Target: IrConditional choice } step => Each(choice, element => step with { Target = element }),
    _ => node
  };

  /// <summary>The choice with something done to what each branch gives, through choices in its branches.</summary>
  private static IrExpr Each(IrExpr value, Func<IrExpr, IrExpr> use)
    => value is IrConditional choice ? new IrConditional(choice.Condition, Each(choice.WhenTrue, use), Each(choice.WhenFalse, use)) : use(value);

  /// <summary>A block whose stores into such a choice, and steps of an element of one, are statements of the branches.</summary>
  private static IrBlock Stores(IrBlock block) {
    var statements = block.Statements.Select(Statement).ToList();
    return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
  }

  private static IrStmt Statement(IrStmt statement) {
    switch (statement) {
      case IrBlock block:
        return Stores(block);
      case IrStore store when IsChosen(store.Array):
        return Branches(store.Array, array => store with { Array = array });
      case IrExprStmt { Expression: IrConditional { Type.IsNumeric: true, WhenTrue: IrStep or IrConditional } stepped }:
        return Branches(stepped, step => new IrExprStmt(step));
      default:
        var blocks = IrTree.Blocks(statement);
        var inner = blocks.Select(Stores).ToList();
        return inner.SequenceEqual(blocks, ReferenceEqualityComparer.Instance) ? statement : IrTree.With(statement, IrTree.Expressions(statement), inner);
    }
  }

  private static IrStmt Branches(IrExpr value, Func<IrExpr, IrStmt> use)
    => value is IrConditional choice ? new IrIf(choice.Condition, new IrBlock([Branches(choice.WhenTrue, use)]), new IrBlock([Branches(choice.WhenFalse, use)])) : use(value);

}
