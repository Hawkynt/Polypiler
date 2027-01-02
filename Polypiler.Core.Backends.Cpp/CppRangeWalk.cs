using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The expressions of a module, each with the ranges of the variables where it stands. An expression the
/// analysis does not follow - in a lambda, in the condition of a loop, in a function that needs more than the
/// budget - is shown without them.
/// </summary>
internal abstract class CppRangeWalk {

  /// <summary>The most statements the analysis of one function visits by default.</summary>
  public const long DefaultBudget = 100_000;

  /// <summary>Takes an expression where it stands; one that stands in several places is shown for each.</summary>
  /// <param name="node">The expression.</param>
  /// <param name="state">The ranges of the variables, or <see langword="null"/> where nothing is known of them.</param>
  protected abstract void Note(IrExpr node, FactState<ValueRange>? state);

  /// <summary>Shows every expression of the functions of a module.</summary>
  /// <param name="module">The module.</param>
  /// <param name="budget">The most statements the analysis of one function may visit.</param>
  protected void Walk(IrModule module, long budget) {
    foreach (var function in module.Functions)
      this.Walk(function, [], budget);
  }

  /// <summary>Shows every expression of a function.</summary>
  /// <param name="function">The function.</param>
  /// <param name="given">The ranges of those of its parameters something is known of where it starts.</param>
  /// <param name="budget">The most statements the analysis may visit.</param>
  protected void Walk(IrFunction function, IReadOnlyList<(IrLocal Parameter, ValueRange Range)> given, long budget) {
    if (!this.TryBlock(function, given, budget))
      this.Refute(IrTree.Nodes(function.Body));
  }

  /// <summary>Whether a variable that holds an integer is written where the analysis does not look: through a reference to it, or by a statement inside an expression.</summary>
  private static bool ChangesUnseen(IrFunction function) => IrTree.Nodes(function.Body).Any(node => node switch {
    IrRef reference => IrReferences.Root(reference.Place) is { Type.IsInteger: true },
    IrBlockValue block => !block.Body.Statements.All(statement => statement is IrDeclare),
    _ => false
  });

  /// <summary>Leaves the function where a number of a parameter is on the wrong side of an end of its range, which no call makes true.</summary>
  private static IrIf Guard(IrLocal parameter, IrBinaryOp outside, Int128 end)
    => new(new IrBinary(outside, new IrLocalRef(parameter), new IrConst(parameter.Type, unchecked((long)end))), new([new IrReturn(null)]), null);

  private bool TryBlock(IrFunction function, IReadOnlyList<(IrLocal Parameter, ValueRange Range)> given, long budget) {
    if (ChangesUnseen(function))
      return false;

    try {
      // The analysis knows numbers, not the constants that stand for them.
      var written = CppNamedNumbers.Written(function);
      var guards = given.SelectMany(known => new IrStmt[] { Guard(known.Parameter, IrBinaryOp.Less, known.Range.Min), Guard(known.Parameter, IrBinaryOp.Greater, known.Range.Max) }).ToList();
      var guarded = guards.Count == 0 ? written : written with { Body = new([.. guards, written.Body]) };
      this.Block(function.Body, written.Body, new RangeAnalysis(guarded, budget));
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

  /// <summary>Shows the expressions of a block, with the states of the block the analysis looked at, which has the same statements.</summary>
  private void Block(IrBlock block, IrBlock analysed, RangeAnalysis ranges) {
    for (var index = 0; index < block.Statements.Count; ++index) {
      var statement = block.Statements[index];
      // The condition of a loop and the filter of a catch are asked where the state in front of the statement no longer holds.
      var isHere = statement is not (IrWhile or IrDoWhile or IrFor or IrTry);
      var expressions = IrTree.Expressions(statement).ToList();
      // Nor does it behind a write beside it: in `rows[m++][m] = v` the second index is another one.
      var state = isHere && expressions.All(expression => TreeDataflow<ValueRange>.Writes(expression).Count == 0) ? ranges.StateAt(new ProgramPoint(analysed, index)) : null;
      foreach (var expression in expressions)
        this.Add(expression, state);
      foreach (var (inner, other) in Inner(statement).Zip(Inner(analysed.Statements[index])))
        this.Block(inner, other, ranges);
    }
  }

  private static IReadOnlyList<IrBlock> Inner(IrStmt statement) => statement is IrBlock nested ? [nested] : IrTree.Blocks(statement);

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

  /// <summary>Whether a type holds every number of another one, both of integers.</summary>
  internal static bool Covers(IrType type, IrType other) => ValueRange.Of(type).Covers(ValueRange.Of(other));

  /// <summary>Whether a type of integers has a number.</summary>
  internal static bool Holds(IrType type, Int128 number) => ValueRange.Of(type).Covers(ValueRange.Of(number));

  /// <summary>The one number an integer can be wherever it stands; <see langword="null"/> where there are more.</summary>
  internal static Int128? OnlyNumber(IrExpr value) => RangeOf(value, null) is { IsEmpty: false, Min: var least, Max: var most } && least == most ? least : null;

  /// <summary>The numbers an integer can be in a state, at worst all of its type.</summary>
  protected static ValueRange RangeOf(IrExpr value, FactState<ValueRange>? state) {
    var type = ValueRange.Of(value.Type);
    switch (value) {
      case IrConst constant:
        return ValueRange.Of(IrOperators.Number(constant.Type, constant.Value));
      case IrConstRef when CppNamedNumbers.Of(value) is { } number:
        return ValueRange.Of(number);
      case IrLocalRef reference:
        return state is null ? type : RangeDomain.Instance.Meet(state.Fact(reference.Local), type);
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
      case IrBinary { Op: IrBinaryOp.Remainder } remainder when CppNamedNumbers.Of(remainder.Right) is { } divisor && divisor > 0 && RangeOf(remainder.Left, state) is { IsEmpty: false } dividend:
        return new(Int128.Clamp(dividend.Min, 1 - divisor, 0), Int128.Clamp(dividend.Max, 0, divisor - 1));
      case IrBinary { Op: IrBinaryOp.Divide } quotient when CppNamedNumbers.Of(quotient.Right) is { } by && by > 0 && RangeOf(quotient.Left, state) is { IsEmpty: false } divided:
        return new(divided.Min / by, divided.Max / by);
      case IrBinary { Op: IrBinaryOp.Or or IrBinaryOp.Xor } bits:
        var (one, other) = (RangeOf(bits.Left, state), RangeOf(bits.Right, state));
        return one.IsEmpty || other.IsEmpty || one.Min < 0 || other.Min < 0 ? type : new(0, Filled(Int128.Max(one.Max, other.Max)));
      case IrBinary { Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical } shift when CppNamedNumbers.Of(shift.Right) is { } count && RangeOf(shift.Left, state) is { IsEmpty: false } shifted:
        return Shifted(shift.Op, shifted, (int)(count & (shift.Type.Bits - 1)), type);
      // So large as two u64 can be, their product is no Int128.
      case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply, Type.Kind: not IrTypeKind.U64 } sum:
        var exact = Exact(sum, state);
        return type.Covers(exact) ? exact : type;
      default:
        return type;
    }
  }

  /// <summary>The largest number of as many bits as a number from 0 on has.</summary>
  private static Int128 Filled(Int128 most) => (Int128.One << (128 - (int)Int128.LeadingZeroCount(most))) - 1;

  /// <summary>What a shift by a constant gives; all of the type where bits get lost or one below zero is moved as bits.</summary>
  private static ValueRange Shifted(IrBinaryOp op, ValueRange value, int count, ValueRange type) {
    if (op == IrBinaryOp.ShiftRight)
      return new(value.Min >> count, value.Max >> count);
    if (value.Min < 0)
      return type;
    if (op == IrBinaryOp.ShiftRightLogical)
      return new(value.Min >> count, value.Max >> count);

    var moved = new ValueRange(value.Min << count, value.Max << count);
    return type.Covers(moved) ? moved : type;
  }

  /// <summary>What a sum, a difference or a product of at most 63 bits and a sign is before it is cut to its type.</summary>
  protected static ValueRange Exact(IrBinary binary, FactState<ValueRange>? state) => Exact(binary.Op, RangeOf(binary.Left, state), RangeOf(binary.Right, state));

  /// <summary>What a sum, a difference or a product of two numbers of at most 63 bits and a sign can be.</summary>
  protected static ValueRange Exact(IrBinaryOp op, ValueRange left, ValueRange right) {
    if (left.IsEmpty || right.IsEmpty)
      return ValueRange.Unreachable;

    Int128[] ends = op switch {
      IrBinaryOp.Add => [left.Min + right.Min, left.Max + right.Max],
      IrBinaryOp.Subtract => [left.Min - right.Max, left.Max - right.Min],
      _ => [left.Min * right.Min, left.Min * right.Max, left.Max * right.Min, left.Max * right.Max]
    };
    return new(ends.Min(), ends.Max());
  }

}
