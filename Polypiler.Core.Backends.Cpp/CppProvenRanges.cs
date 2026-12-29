using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis;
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
internal sealed class CppProvenRanges {

  private static readonly ValueRange _int = ValueRange.Of(IrType.I32);

  private readonly Dictionary<IrExpr, bool> _fits = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrExpr, bool> _narrow = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrExpr, Int128> _counts = new(ReferenceEqualityComparer.Instance);

  /// <summary>Analyses the functions of a module.</summary>
  /// <param name="module">The module as it is written: the nodes asked about are the ones in it.</param>
  /// <param name="budget">The most statements the analysis of one function may visit; one that needs more proves nothing.</param>
  public CppProvenRanges(IrModule module, long budget = DefaultBudget) {
    foreach (var function in module.Functions)
      if (!this.TryBlock(function, budget))
        this.Refute(IrTree.Nodes(function.Body));
  }

  /// <summary>The most statements the analysis of one function visits by default.</summary>
  public const long DefaultBudget = 100_000;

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

  /// <summary>Whether a variable that holds an integer is written where the analysis does not look: through a reference to it, or by a statement inside an expression.</summary>
  private static bool ChangesUnseen(IrFunction function) => IrTree.Nodes(function.Body).Any(node => node switch {
    IrRef reference => IrReferences.Root(reference.Place) is { Type.IsInteger: true },
    IrBlockValue block => !block.Body.Statements.All(statement => statement is IrDeclare),
    _ => false
  });

  private bool TryBlock(IrFunction function, long budget) {
    if (ChangesUnseen(function))
      return false;

    try {
      this.Block(function.Body, new RangeAnalysis(function, budget));
      return true;
    } catch (FactBudgetException) {
      return false;
    }
  }

  /// <summary>Notes that nothing is proven of nodes where they stand.</summary>
  private void Refute(IEnumerable<IrExpr> nodes) {
    foreach (var node in nodes)
      this.Note(node, null);
  }

  private void Block(IrBlock block, RangeAnalysis ranges) {
    for (var index = 0; index < block.Statements.Count; ++index) {
      var statement = block.Statements[index];
      // The condition of a loop and the filter of a catch are asked where the state in front of the statement no longer holds.
      var isHere = statement is not (IrWhile or IrDoWhile or IrFor or IrTry);
      foreach (var expression in IrTree.Expressions(statement))
        this.Add(expression, isHere && TreeDataflow<ValueRange>.Writes(expression).Count == 0 ? ranges.StateAt(new ProgramPoint(block, index)) : null);
      foreach (var inner in statement is IrBlock nested ? [nested] : IrTree.Blocks(statement))
        this.Block(inner, ranges);
    }
  }

  /// <summary>Notes what is proven of an expression and all in it; nothing without a state.</summary>
  private void Add(IrExpr expression, FactState<ValueRange>? state) {
    // What stands in a lambda is evaluated elsewhere, and what stands in the statements of a value knows variables of its own.
    if (state is null || expression is IrLambda or IrBlockValue) {
      this.Refute(IrTree.Nodes(expression));
      return;
    }

    this.Note(expression, state);
    foreach (var operand in IrTree.Operands(expression))
      this.Add(operand, state);
  }

  private void Note(IrExpr node, FactState<ValueRange>? state) {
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

  /// <summary>The numbers an integer can be in a state, at worst all of its type.</summary>
  private static ValueRange RangeOf(IrExpr value, FactState<ValueRange> state) {
    var type = ValueRange.Of(value.Type);
    switch (value) {
      case IrConst constant:
        return ValueRange.Of(IrOperators.Number(constant.Type, constant.Value));
      case IrLocalRef reference:
        return RangeDomain.Instance.Meet(state.Fact(reference.Local), type);
      case IrArrayLength or IrCollection { Op: IrCollectionOp.ListCount } or IrIntrinsic { Op: IrIntrinsicOp.StrLength }:
        return type with { Min = 0 };
      case IrConvert { Operand.Type: { IsInteger: true, IsEnum: false } } convert:
        var operand = RangeOf(convert.Operand, state);
        return type.Covers(operand) ? operand : type;
      case IrConditional choice:
        return RangeDomain.Instance.Join(RangeOf(choice.WhenTrue, state), RangeOf(choice.WhenFalse, state));
      case IrBinary { Op: IrBinaryOp.And } mask:
        var (left, right) = (RangeOf(mask.Left, state), RangeOf(mask.Right, state));
        return left.Min < 0 && right.Min < 0 ? type : new(0, left.Min < 0 ? right.Max : right.Min < 0 ? left.Max : Int128.Min(left.Max, right.Max));
      case IrBinary { Op: IrBinaryOp.Remainder, Right: IrConst { Value: > 0 } divisor } remainder when RangeOf(remainder.Left, state) is var dividend && dividend.Min >= 0:
        return new(0, Int128.Min(dividend.Max, divisor.Value - 1));
      // So large as two u64 can be, their product is no Int128.
      case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply, Type.Kind: not IrTypeKind.U64 } sum:
        var exact = Exact(sum, state);
        return type.Covers(exact) ? exact : type;
      default:
        return type;
    }
  }

  /// <summary>What a sum, a difference or a product of at most 63 bits and a sign is before it is cut to its type.</summary>
  private static ValueRange Exact(IrBinary binary, FactState<ValueRange> state) {
    var (left, right) = (RangeOf(binary.Left, state), RangeOf(binary.Right, state));
    if (left.IsEmpty || right.IsEmpty)
      return ValueRange.Unreachable;

    Int128[] ends = binary.Op switch {
      IrBinaryOp.Add => [left.Min + right.Min, left.Max + right.Max],
      IrBinaryOp.Subtract => [left.Min - right.Max, left.Max - right.Min],
      _ => [left.Min * right.Min, left.Min * right.Max, left.Max * right.Min, left.Max * right.Max]
    };
    return new(ends.Min(), ends.Max());
  }

}
