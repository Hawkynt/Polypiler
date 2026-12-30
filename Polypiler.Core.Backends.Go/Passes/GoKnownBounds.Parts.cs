using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>A part of an array or a view that lies in it: the positions of <c>x[low:high]</c>.</summary>
/// <param name="Low">The first position; <see langword="null"/> for the start of the array.</param>
/// <param name="High">The position behind the last; <see langword="null"/> for the end of the array.</param>
/// <param name="MayCross">Whether <paramref name="High"/> may lie in front of <paramref name="Low"/>, where the part is empty: <c>x[low:max(high, low)]</c>.</param>
public sealed record GoPart(IrExpr? Low, IrExpr? High, bool MayCross = false);

// The parts of an array (#4066). JavaScript clamps the positions of a part, and the clamps say that it lies in the array:
// min(6, n) of an array of n elements is a position in it.
public sealed partial class GoKnownBounds {

  /// <summary>The array or the view whose part is being rewritten: reading its length once less changes nothing, since the part reads it as well.</summary>
  private IrExpr? _whole;

  /// <summary>The parts of arrays and views that lie in them whatever the values are.</summary>
  /// <param name="module">The module as it is written.</param>
  /// <returns>The parts by their nodes; one that stands in several places is there where it is the same in all of them.</returns>
  public static IReadOnlyDictionary<IrExpr, GoPart> Parts(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var parts = new Dictionary<IrExpr, GoPart>(ReferenceEqualityComparer.Instance);
    Fitting(module, GoNullness.Of(module), parts);
    return parts;
  }

  /// <summary>Whether an expression is a part of an array or a view, with a position.</summary>
  private static bool IsPart(IrExpr expression) => expression is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice, Arguments.Count: > 1 };

  /// <summary>Whether an expression names something nothing in the same expression can change, read twice for the same.</summary>
  private static bool IsPlace(IrExpr expression) => expression switch {
    IrLocalRef or IrGlobalRef or IrConstRef => true,
    IrFieldLoad load => IsPlace(load.Target),
    IrUnwrap unwrap => IsPlace(unwrap.Value),
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var array] } => IsPlace(array),
    _ => false
  };

  /// <summary>An array without the view of its whole.</summary>
  private static IrExpr Array(IrExpr whole) => whole is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var array] } ? array : whole;

  /// <summary>Whether two expressions a part consists of have one value: nothing between them writes.</summary>
  private static bool IsSame(IrExpr left, IrExpr right) => ReferenceEquals(left, right) || (left.Type == right.Type && (left, right) switch {
    (IrConst first, IrConst second) => first.Value == second.Value,
    (IrLocalRef first, IrLocalRef second) => first.Local == second.Local,
    (IrGlobalRef first, IrGlobalRef second) => first.Global.Name == second.Global.Name,
    (IrConstRef first, IrConstRef second) => first.Constant.Name == second.Constant.Name,
    (IrFieldLoad first, IrFieldLoad second) => ReferenceEquals(first.Field, second.Field) && IsSame(first.Target, second.Target),
    (IrConvert first, IrConvert second) => first.Contract == second.Contract && IsSame(first.Operand, second.Operand),
    (IrUnary first, IrUnary second) => first.Op == second.Op && IsSame(first.Operand, second.Operand),
    (IrBinary first, IrBinary second) => first.Op == second.Op && IsSame(first.Left, second.Left) && IsSame(first.Right, second.Right),
    (IrIntrinsic first, IrIntrinsic second) => first.Op == second.Op && AreSame(first, second),
    (IrUnwrap, IrUnwrap) or (IrConditional, IrConditional) or (IrArrayLength, IrArrayLength) or (IrArrayLoad, IrArrayLoad) => AreSame(left, right),
    _ => false
  });

  private static bool AreSame(IrExpr left, IrExpr right) => IrPurity.Operands(left).Zip(IrPurity.Operands(right)).All(pair => IsSame(pair.First, pair.Second));

  /// <summary>Whether an expression computes a number from what it reads and does nothing else.</summary>
  private static bool IsCalm(IrExpr expression) => IsPlace(expression) || (expression switch {
    IrConst or IrConvert or IrBinary or IrUnary or IrConditional or IrArrayLength or IrArrayLoad => true,
    IrIntrinsic operation => operation.Type is { IsInteger: true } or { IsFloat: true } && IrPurity.IsSideEffectFreeNode(operation),
    _ => false
  } && IrPurity.Operands(expression).All(IsCalm));

  /// <summary>Whether the parts of an operation can be told by its positions.</summary>
  private static bool IsReadable(IrExpr expression)
    => IsPart(expression) && IrPurity.Operands(expression) is var operands && IsPlace(operands[0]) && operands.Skip(1).All(IsCalm);

  /// <summary>Whether an expression is the length of an array or a view.</summary>
  private static bool IsLengthOf(IrExpr expression, IrExpr whole)
    => expression is IrArrayLength { Array: var array } ? IsSame(array, Array(whole)) : expression is IrIntrinsic { Op: IrIntrinsicOp.ViewLength, Arguments: [var view] } && IsSame(Array(view), Array(whole));

  /// <summary>The positions of a part without the clamps whose answer is known.</summary>
  private IrExpr Unclamped(IrExpr part, ProgramPoint? point) {
    var operands = IrTree.Operands(part);
    var outer = this._whole;
    this._whole = operands[0];
    var written = operands.Select((operand, index) => index == 0 ? operand : this.Expression(operand, point)).ToList();
    this._whole = outer;
    return Same(written, operands) ? part : IrTree.With(part, written);
  }

  /// <summary>The slice expression a part is; <see langword="null"/> where it may leave the array.</summary>
  private GoPart? PartOf(IrExpr expression, ProgramPoint? point) {
    if (!IsReadable(expression))
      return null;

    var (whole, start) = (IrPurity.Operands(expression)[0], IrPurity.Operands(expression)[1]);
    var proof = new Positions(this, whole, point);
    if (!proof.IsInside(start))
      return null;

    var low = IsZero(start) ? null : start;
    if (IrPurity.Operands(expression) is not [_, _, var count])
      return new(low, null);

    // The end is what the start was taken from, max(end - start, 0), or the count itself behind a start of 0.
    var isClamped = count is IrIntrinsic { Op: IrIntrinsicOp.Max, Arguments: [_, var least] } && IsZero(least);
    var rest = isClamped ? ((IrIntrinsic)count).Arguments[0] : count;
    var end = low is null ? rest : rest is IrBinary { Op: IrBinaryOp.Subtract } difference && IsSame(difference.Right, start) ? difference.Left : null;
    if (end is null)
      return null;

    if (!proof.IsInside(end))
      return low is null && isClamped && proof.IsBelow(end) ? new(null, count) : null;

    if (IsLengthOf(end, whole))
      return new(low, null);

    if (low is null || this.IsOrdered(low, end, whole, point))
      return new(low, end);

    return isClamped ? new(low, end, true) : null;
  }

  private static bool IsZero(IrExpr expression) => expression is IrConst { Type.IsInteger: true, Value: 0 };

  /// <summary>Whether the start of a part is never behind its end: <c>min(8, n)</c> and <c>min(16, n)</c>, <c>max(n - 4, 0)</c> and <c>max(n - 2, 0)</c>.</summary>
  private bool IsOrdered(IrExpr start, IrExpr end, IrExpr whole, ProgramPoint? point) => (start, end) switch {
    (IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Arguments: [var first, var limit] } least, IrIntrinsic { Arguments: [var last, var other] } most) when least.Op == most.Op && IsSame(limit, other)
      => this.IsOrdered(first, last, whole, point),
    (IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Arguments: [var limit, var first] } least, IrIntrinsic { Arguments: [var other, var last] } most) when least.Op == most.Op && IsSame(limit, other)
      => this.IsOrdered(first, last, whole, point),
    // Neither sum leaves its type: a length less something.
    (IrBinary { Op: IrBinaryOp.Add, Left: var length, Right: IrConst { Value: <= 0 } less }, IrBinary { Op: IrBinaryOp.Add, Left: var same, Right: IrConst { Value: <= 0 } fewer }) when IsLengthOf(length, whole) && IsLengthOf(same, whole)
      => less.Value <= fewer.Value,
    _ => IsSame(start, end) || this.Holds(start, end, point)
  };

  /// <summary>The value of a choice by the sign of a number that is never negative, <c>min(h, n)</c> for <c>h &lt; 0 ? max(n + h, 0) : min(h, n)</c>; <see langword="null"/> where the sign is open or the number is not read there.</summary>
  private IrExpr? Decided(IrExpr expression, ProgramPoint? point)
    => this._whole is { } whole && expression is IrConditional { Condition: IrBinary { Op: IrBinaryOp.Less, Left: var number, Right: IrConst zero }, WhenFalse: var kept } && Positions.Sign(zero) == 0 && IrTree.Nodes(kept).Any(node => IsSame(node, number)) && new Positions(this, whole, point).IsNeverNegative(number)
      ? kept
      : null;

  /// <summary>
  /// What is known of the positions in one array. Everything said of a floating-point number holds where it is no
  /// <c>NaN</c>, which the conversion of a position makes 0.
  /// </summary>
  private sealed class Positions(GoKnownBounds bounds, IrExpr whole, ProgramPoint? point) {

    /// <summary>The numbers whose sign a choice around has asked for.</summary>
    private readonly List<(IrExpr Value, bool IsNegative)> _signs = [];

    /// <summary>Whether a number is from 0 up to the length.</summary>
    public bool IsInside(IrExpr position) => this.IsNeverNegative(position) && this.IsBelow(position);

    /// <summary>Whether a number is never below 0.</summary>
    public bool IsNeverNegative(IrExpr number) => this.Has(number, false) || number switch {
      IrConst constant => Sign(constant) >= 0,
      IrArrayLength => true,
      IrIntrinsic { Op: IrIntrinsicOp.ViewLength } => true,
      IrConvert conversion when this.Keeps(conversion) => this.IsNeverNegative(conversion.Operand),
      IrIntrinsic { Op: IrIntrinsicOp.Truncate, Arguments: [var value] } => this.IsNeverNegative(value),
      IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: var values } => values.All(this.IsNeverNegative),
      IrIntrinsic { Op: IrIntrinsicOp.Max, Arguments: var values } => values.Any(this.IsNeverNegative),
      IrConditional choice => this.InBoth(choice, this.IsNeverNegative),
      _ => false
    } || (number.Type.IsInteger && bounds.Range(number, point).Min >= 0);

    /// <summary>Whether a number is never above 0.</summary>
    private bool IsNeverPositive(IrExpr number) => this.Has(number, true) || number switch {
      IrConst constant => Sign(constant) <= 0,
      IrConvert conversion when this.Keeps(conversion) => this.IsNeverPositive(conversion.Operand),
      IrIntrinsic { Op: IrIntrinsicOp.Truncate, Arguments: [var value] } => this.IsNeverPositive(value),
      _ => false
    } || (number.Type.IsInteger && bounds.Range(number, point).Max <= 0);

    /// <summary>Whether a number is never above the length.</summary>
    public bool IsBelow(IrExpr number) => IsLengthOf(number, whole) || number switch {
      IrConvert conversion when this.Keeps(conversion) => this.IsBelow(conversion.Operand),
      IrIntrinsic { Op: IrIntrinsicOp.Truncate, Arguments: [var value] } => this.IsBelow(value),
      IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: var values } => values.Any(this.IsBelow),
      IrIntrinsic { Op: IrIntrinsicOp.Max, Arguments: var values } => values.All(this.IsBelow),
      IrConditional choice => this.InBoth(choice, this.IsBelow),
      // Neither leaves its type: a number that is not negative less another one. An unsigned difference would.
      IrBinary { Op: IrBinaryOp.Add, Left: var left, Right: var right } when IsSigned(number.Type) => (this.IsInside(left) && this.IsNeverPositive(right)) || (this.IsInside(right) && this.IsNeverPositive(left)),
      IrBinary { Op: IrBinaryOp.Subtract, Left: var left, Right: var right } when IsSigned(number.Type) => this.IsInside(left) && this.IsNeverNegative(right),
      _ => false
    } || this.IsNeverPositive(number);

    private bool Has(IrExpr number, bool isNegative) => this._signs.Any(sign => sign.IsNegative == isNegative && IsSame(sign.Value, number));

    /// <summary>Whether something holds for both values of a choice, each where the condition gives it.</summary>
    private bool InBoth(IrConditional choice, Func<IrExpr, bool> holds) {
      // Of NaN both are said.
      var sign = choice.Condition is IrBinary { Op: IrBinaryOp.Less or IrBinaryOp.GreaterOrEqual, Right: IrConst zero } test && Sign(zero) == 0 ? test : null;
      return Where(choice.WhenTrue, sign?.Op == IrBinaryOp.Less) && Where(choice.WhenFalse, sign?.Op == IrBinaryOp.GreaterOrEqual);

      bool Where(IrExpr value, bool isNegative) {
        if (sign is null)
          return holds(value);

        this._signs.Add((sign.Left, isNegative));
        var answer = holds(value);
        this._signs.RemoveAt(this._signs.Count - 1);
        return answer;
      }
    }

    /// <summary>
    /// Whether a conversion leaves the order of a number, 0 and the length as it is: one of an integer that fits, one to a
    /// <c>f64</c>, which holds every length, and one of a floating-point number, whose value is cut or clamped.
    /// </summary>
    private bool Keeps(IrConvert conversion) => conversion.Type.IsInteger
      ? conversion.Operand.Type.IsFloat ? conversion.Type.Bits >= 32 : conversion.Operand.Type.IsInteger && ValueRange.Of(conversion.Type).Covers(bounds.Range(conversion.Operand, point))
      : conversion.Type.Representation == IrType.F64 && (conversion.Operand.Type.IsFloat || conversion.Operand.Type.IsInteger);

    private static bool IsSigned(IrType type) => type.Representation == IrType.F64 || type is { IsInteger: true, IsSigned: true };

    /// <summary>The sign of a constant, 0 for <c>NaN</c>.</summary>
    public static int Sign(IrConst constant) => constant.Type.IsFloat
      ? IrOperators.Float(constant.Type, constant.Value) is var number && double.IsNaN(number) ? 0 : Math.Sign(number)
      : IrOperators.Number(constant.Type, constant.Value).CompareTo(0);

  }

}
