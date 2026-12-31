using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// Copies of whole lists (#4308). A frontend copies the part of a list between two positions with a function of the module,
/// which clamps both; from 0 up to the largest <c>int32</c> that is every element, and Go's own copy of a list. What a
/// function does is read off its body with these two positions, not off its name.
/// </summary>
public sealed class GoListCopies {

  /// <summary>A position in the list: a number, or the length.</summary>
  private readonly record struct Position(long? Number) {

    public static Position Length => new(null);

    /// <summary>Whether it is never above another one: no list is longer than the largest <c>int32</c>.</summary>
    public bool IsAtMost(Position other) => (this.Number, other.Number) switch {
      (null, null) => true,
      (null, long number) => number >= int.MaxValue,
      (long number, null) => number <= 0,
      (long first, long second) => first <= second
    };

  }

  private readonly HashSet<string> _copies;

  private GoListCopies(HashSet<string> copies) => this._copies = copies;

  /// <summary>The functions of a module that copy a list between two positions.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The functions.</returns>
  public static GoListCopies Of(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return new(module.Functions.Where(IsCopy).Select(function => function.Name).ToHashSet(StringComparer.Ordinal));
  }

  /// <summary>A call that copies a whole list as the copy of the list; <see langword="null"/> for any other expression.</summary>
  /// <param name="expression">An expression whose operands are rewritten already.</param>
  /// <returns>The copy, or <see langword="null"/>.</returns>
  public IrExpr? Rewrite(IrExpr expression)
    => expression is IrCall { Arguments: [var list, IrConst { Value: 0 }, IrConst { Value: int.MaxValue }] } call && this._copies.Contains(call.Function)
      ? new IrCollection(IrCollectionOp.ListFromArray, call.Type, [new IrCollection(IrCollectionOp.ListCopyToArray, IrType.Array(call.Type.Element!), [list])]) { Origins = call.Origins }
      : null;

  private static bool IsCopy(IrFunction function) {
    if (function is not { ReturnType: { IsList: true } type, Parameters: [var list, { IsReference: false } start, { IsReference: false } end] } || list.IsReference || list.Type != type || start.Type != IrType.I32 || end.Type != IrType.I32)
      return false;

    var known = new Dictionary<IrLocal, Position> { [start] = new(0), [end] = new(int.MaxValue) };
    IrLocal? copy = null;
    var isFilled = false;
    foreach (var statement in function.Body.Statements)
      switch (statement) {
        case IrDeclare { Initializer: IrCollection { Op: IrCollectionOp.ListNew } } made when copy is null:
          copy = made.Local;
          break;
        case IrDeclare { Initializer: { } initializer } declaration when Of(initializer, list, known) is { } position:
          known[declaration.Local] = position;
          break;
        case IrWhile loop when !isFilled && copy is not null && AddsAll(loop, list, copy, known):
          isFilled = true;
          break;
        case IrReturn { Value: IrLocalRef returned }:
          return isFilled && returned.Local == copy;
        default:
          return false;
      }

    return false;
  }

  /// <summary>Whether a loop adds each element of a list, from the first to the last, to another one.</summary>
  private static bool AddsAll(IrWhile loop, IrLocal list, IrLocal copy, Dictionary<IrLocal, Position> known)
    => loop is {
      Condition: IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var counter }, Right: var limit },
      Body.Statements: [
        IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [IrLocalRef filled, IrCollection { Op: IrCollectionOp.ListGet, Arguments: [IrLocalRef source, IrLocalRef index] }] } },
        IrAssign { Value: IrBinary { Op: IrBinaryOp.Add, Left: IrLocalRef stepped, Right: IrConst { Value: 1 } } } step
      ]
    } && filled.Local == copy && source.Local == list && index.Local == counter && step.Local == counter && stepped.Local == counter
      && known.TryGetValue(counter, out var first) && first.Number == 0 && Of(limit, list, known) == Position.Length;

  /// <summary>The position an expression is; <see langword="null"/> where that is open.</summary>
  private static Position? Of(IrExpr expression, IrLocal list, Dictionary<IrLocal, Position> known) {
    switch (expression) {
      case IrConst { Type.IsInteger: true } constant:
        return new(constant.Value);
      case IrLocalRef read:
        return known.TryGetValue(read.Local, out var held) ? held : null;
      case IrCollection { Op: IrCollectionOp.ListCount, Arguments: [IrLocalRef counted] }:
        return counted.Local == list ? Position.Length : null;
      case IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [var left, var right] } when Of(left, list, known) is { } first && Of(right, list, known) is { } second:
        return first.IsAtMost(second) ? first : second.IsAtMost(first) ? second : null;
      case IrConditional { Condition: IrBinary { Op: IrBinaryOp.Less } test } choice when Of(test.Left, list, known) is { Number: { } low } && Of(test.Right, list, known) is { Number: { } high }:
        return Of(low < high ? choice.WhenTrue : choice.WhenFalse, list, known);
      default:
        return null;
    }
  }

}
