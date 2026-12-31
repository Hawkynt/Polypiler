using System.Collections.Generic;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The whole numbers the floats made of integers can be, by the ranges of the variables where they stand:
/// <c>(double)j * 8</c> below <c>j &lt; 8</c> is a number from 0 to 56. Sums, differences and products of integers and
/// whole constants count, as long as no partial result reaches 2^53, where a double begins to skip integers, and none may
/// be <c>-0</c>, which no integer is. An expression that stands in several places is what it can be in any of them.
/// </summary>
internal sealed class CppWholeTrees : CppRangeWalk {

  /// <summary>The bound no value reaches.</summary>
  private const long Limit = 1L << 53;

  private readonly Dictionary<IrExpr, ValueRange?> _ranges = new(ReferenceEqualityComparer.Instance);

  /// <summary>Analyses the functions of a module.</summary>
  /// <param name="module">The module: the nodes asked about are the ones in it.</param>
  /// <param name="budget">The most statements the analysis of one function may visit; in one that needs more only the types bound the integers.</param>
  public CppWholeTrees(IrModule module, long budget = DefaultBudget) => this.Walk(module, budget);

  /// <summary>The whole numbers a float can be wherever it stands; <see langword="null"/> where it need not be one.</summary>
  /// <param name="value">The float.</param>
  public ValueRange? Of(IrExpr value) => this._ranges.GetValueOrDefault(value);

  protected override void Note(IrExpr node, FactState<ValueRange>? state) {
    if (node.Type != IrType.F64 || node is not (IrBinary or IrConvert))
      return;

    var range = Whole(node, state);
    this._ranges[node] = this._ranges.TryGetValue(node, out var known) ? known is { } before && range is { } here ? RangeDomain.Instance.Join(before, here) : null : range;
  }

  private static ValueRange? Whole(IrExpr value, FactState<ValueRange>? state) {
    switch (value) {
      case IrConst constant when IrOperators.Float(constant.Type, constant.Value) is var number:
        return double.IsInteger(number) && double.Abs(number) < Limit && !(number == 0 && double.IsNegative(number)) ? ValueRange.Of((long)number) : null;
      case IrConvert { Operand: { Type: { IsInteger: true, IsEnum: false } } operand }:
        return Exactly(RangeOf(operand, state));
      case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } binary when Whole(binary.Left, state) is { } left && Whole(binary.Right, state) is { } right:
        // 0 * -3 is -0.
        return binary.Op == IrBinaryOp.Multiply && (left.Min < 0 || right.Min < 0) ? null : Exactly(Exact(binary.Op, left, right));
      default:
        return null;
    }
  }

  private static ValueRange? Exactly(ValueRange range) => !range.IsEmpty && range.Min > -Limit && range.Max < Limit ? range : null;

}
