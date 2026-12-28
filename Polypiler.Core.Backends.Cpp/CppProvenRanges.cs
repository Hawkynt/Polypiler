using System;
using System.Collections.Generic;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// What the ranges of the variables prove of the integers of a module (#3612): the sums, differences and
/// products of <c>i32</c> that cannot overflow, the conversions to <c>i32</c> that lose nothing, and the most a
/// shift count can be. C++ leaves the overflow of a signed integer undefined, so its operators stand only where
/// they are proven to fit. A node counts by its identity: one that stands in several places is proven where it
/// is in all of them, and one the analysis does not reach is not.
/// </summary>
internal sealed class CppProvenRanges : CppRangeWalk {

  private static readonly ValueRange _int = ValueRange.Of(IrType.I32);

  private readonly Dictionary<IrExpr, bool> _fits = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrExpr, bool> _narrow = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrExpr, Int128> _counts = new(ReferenceEqualityComparer.Instance);

  /// <summary>Analyses the functions of a module.</summary>
  /// <param name="module">The module as it is written: the nodes asked about are the ones in it.</param>
  /// <param name="budget">The most statements the analysis of one function may visit; one that needs more proves nothing.</param>
  public CppProvenRanges(IrModule module, long budget = DefaultBudget) => this.Walk(module, budget);

  /// <summary>Whether a sum, a difference or a product of <c>i32</c> cannot overflow, or a conversion to <c>i32</c> loses nothing.</summary>
  /// <param name="value">The expression.</param>
  public bool Fits(IrExpr value) => this._fits.GetValueOrDefault(value);

  /// <summary>Whether a conversion of an <c>i64</c> computes the same in <c>i32</c>: every partial result fits one.</summary>
  /// <param name="value">The conversion.</param>
  public bool IsNarrow(IrExpr value) => this._narrow.GetValueOrDefault(value);

  /// <summary>Whether a shift count is known to be from 0 on and below the width.</summary>
  /// <param name="count">The count.</param>
  /// <param name="bits">The width.</param>
  public bool IsCount(IrExpr count, int bits) => this._counts.TryGetValue(count, out var most) && most < bits;

  protected override void Note(IrExpr node, FactState<ValueRange>? state) {
    switch (node) {
      case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } sum when sum.Type == IrType.I32:
        Mark(this._fits, sum, state is not null && IsInt(Exact(sum, state)));
        break;
      case IrConvert { Operand.Type.Kind: IrTypeKind.I64 } convert when convert.Type == IrType.I32:
        Mark(this._fits, convert, state is not null && IsInt(RangeOf(convert.Operand, state)));
        Mark(this._narrow, convert, state is not null && convert.Operand is IrBinary && IsNarrow(convert.Operand, state));
        break;
      case IrBinary { Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical, Right: { Type.IsInteger: true } count }:
        var range = state is null ? ValueRange.Unknown : RangeOf(count, state);
        var most = range.IsEmpty || range.Min < 0 ? Int128.MaxValue : range.Max;
        this._counts[count] = Int128.Max(most, this._counts.GetValueOrDefault(count));
        break;
    }
  }

  private static void Mark(Dictionary<IrExpr, bool> marks, IrExpr node, bool isProven) => marks[node] = isProven && marks.GetValueOrDefault(node, true);

  private static bool IsInt(ValueRange range) => !range.IsEmpty && _int.Covers(range);

  /// <summary>Whether an <c>i64</c> and all it is computed from are numbers of an <c>i32</c>.</summary>
  private static bool IsNarrow(IrExpr value, FactState<ValueRange> state) => IsInt(RangeOf(value, state))
    && (value is IrConst || CppWideRanges.Leaf(value) is not null
      || (value is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } binary && IsNarrow(binary.Left, state) && IsNarrow(binary.Right, state)));

}
