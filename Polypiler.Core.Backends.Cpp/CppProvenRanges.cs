using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// What the ranges of the variables prove of the integers of a module (#3612): the sums, differences and
/// products of <c>i32</c> that cannot overflow, the conversions to <c>i32</c> that lose nothing, and the most a
/// shift count can be; the indices that are inside of an array of a known length (#4128) and the lengths that are never negative (#4444). C++ leaves the overflow of a signed integer undefined, so its operators stand only where
/// they are proven to fit. A node counts by its identity: one that stands in several places is proven where it
/// is in all of them, and one the analysis does not reach is not.
/// </summary>
internal sealed partial class CppProvenRanges : CppRangeWalk {

  private static readonly ValueRange _int = ValueRange.Of(IrType.I32);

  private readonly Dictionary<IrExpr, bool> _fits = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrExpr, bool> _narrow = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrExpr, Int128> _counts = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrExpr, ValueRange?> _indices = new(ReferenceEqualityComparer.Instance);

  /// <summary>Analyses the functions of a module.</summary>
  /// <param name="module">The module as it is written: the nodes asked about are the ones in it.</param>
  /// <param name="budget">The most statements the analysis of one function may visit; one that needs more proves nothing.</param>
  /// <param name="isComplete">Whether no call is added any more; before that, a library function may still get one.</param>
  public CppProvenRanges(IrModule module, long budget = DefaultBudget, bool isComplete = false) {
    var filled = CppFills.Written(module);
    foreach (var function in module.Functions)
      foreach (var index in Indices(function, filled))
        this._indices[index] = null;
    this.WalkCallersFirst(module, budget, isComplete);
  }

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

  /// <summary>Whether an index is from 0 on and below a length wherever it stands.</summary>
  /// <param name="index">The index.</param>
  /// <param name="length">The number of elements.</param>
  public bool IsInside(IrExpr index, long length) => this._indices.GetValueOrDefault(index) is { Min: var least, Max: var most } && least >= 0 && most < length;

  /// <summary>Whether a length is known to be one an array may have.</summary>
  /// <param name="length">The length of a new array.</param>
  public bool IsLength(IrExpr length) => CppNamedNumbers.Of(length) is { } number ? number >= 0 && number <= int.MaxValue : this.IsInside(length, 1L << 31);

  /// <summary>The indices of the elements a function reads and writes, and the lengths of the arrays it makes.</summary>
  private static IEnumerable<IrExpr> Indices(IrFunction function, HashSet<string> filled) => IrTree.Nodes(function.Body).Select(node => node switch {
    IrArrayLoad load => load.Index,
    IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListSet } element => element.Arguments[1],
    IrNewArray made => made.Length,
    IrBinary test => CppDecidedSizes.TestOf(test)?.Index ?? CppDecidedSizes.SignOf(test)?.Index,
    IrIntrinsic { Op: IrIntrinsicOp.StrCodeUnitAt } unit => unit.Arguments[1],
    IrCall { Function: var name } call when filled.Contains(name) => call.Arguments[0],
    IrIntrinsic { Op: IrIntrinsicOp.StackAlloc, Arguments: [var length] } => length,
    IrIntrinsic { Op: IrIntrinsicOp.StrSubstring } part => CppTextParts.CounterOf(part),
    _ => null
  }).Concat(CppTables.Statements(function.Body).OfType<IrStore>().Select(store => store.Index)).OfType<IrExpr>();

  protected override void Note(IrExpr node, FactState<ValueRange>? state) {
    if (this._indices.TryGetValue(node, out var known)) {
      // Where nothing is known, and where nothing ever gets, the index may be any number.
      var index = state is null || RangeOf(node, state) is not { IsEmpty: false } range ? _int : range;
      this._indices[node] = known is { } before ? RangeDomain.Instance.Join(before, index) : index;
    }

    this.NoteCall(node, state);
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
      || (value is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } binary && IsNarrow(binary.Left, state) && IsNarrow(binary.Right, state))
      || (value is IrBinary { Op: IrBinaryOp.Divide or IrBinaryOp.Remainder, Right: IrConst { Value: > 0 and <= int.MaxValue } } division && IsNarrow(division.Left, state)));

}
