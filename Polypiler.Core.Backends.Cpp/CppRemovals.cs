using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>A loop that moves consecutive elements of a list to the end of another, and does nothing else (#3610).</summary>
/// <param name="Into">The list appended to.</param>
/// <param name="List">The list the elements are removed from.</param>
/// <param name="Index">The index every one of them has when it is removed.</param>
internal sealed record CppRemoval(IrExpr Into, IrExpr List, IrExpr Index);

/// <summary>
/// The loops that are one <c>insert</c> and one <c>erase</c> of the standard library (#3610): what
/// JavaScript's <c>splice</c> arrives as. Whether both names hold one list at run time, and whether the range
/// lies inside, is for the helper to ask.
/// </summary>
internal static class CppRemovals {

  /// <summary>The removal a loop is, which its counter counts down to 0, or <see langword="null"/>.</summary>
  /// <param name="counter">The counter, the number of elements when the loop begins.</param>
  /// <param name="loop">The loop.</param>
  public static CppRemoval? Of(IrLocal counter, IrFor loop)
    => counter.Type == IrType.I32 && CppCounters.StepOf(loop.Step.Statements[0]) is { IsByOne: true, IsUp: false }
      && loop.Condition is IrBinary { Op: IrBinaryOp.Greater, Left: IrLocalRef { Local: var compared }, Right: IrConst { Value: 0 } } && compared == counter
      && loop.Body.Statements is [
        IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [var into, IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, var index] }] } },
        IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListRemoveAt, Arguments: [var shortened, var removed] } }]
      && shortened == list && removed == index && into != list && CppAppends.IsPath(into) && CppAppends.IsPath(list)
      && (index is IrConst || (index is IrLocalRef { Local: var at } && at != counter)) ? new(into, list, index) : null;

}
