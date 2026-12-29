using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The whole numbers the counters of the loops around a statement can be (#3748), and with them the counts of shifts, such
/// as <c>i * 8</c> and <c>56 - i * 8</c>. JavaScript computes both as a <c>double</c>, so the type of a counter does not matter.
/// </summary>
internal sealed class CppWordCounters {

  /// <summary>Beyond this nothing is known, so that no step and no operation leaves its type.</summary>
  private const long Limit = 1L << 30;

  private readonly Dictionary<IrLocal, (long Least, long Most)> _counters = [];

  private readonly Dictionary<IrExpr, long?> _counts = new(ReferenceEqualityComparer.Instance);

  private readonly Func<IrCall, bool> _givesBack;

  /// <summary>Knows no counter yet.</summary>
  /// <param name="givesBack">Whether a call gives back its argument, or throws where that has a fraction.</param>
  public CppWordCounters(Func<IrCall, bool> givesBack) => this._givesBack = givesBack;

  /// <summary>Notes the counts of the shifts in an expression where it stands.</summary>
  /// <param name="shift">The expression, without what is inside of it.</param>
  public void Note(IrExpr shift) {
    if (shift is not IrBinary { Type.IsBigInt: true, Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight, Right: var count })
      return;

    // An expression that stands in several places is known where it is in all of them.
    long? most = this.RangeOf(count) is ( >= 0, var highest) ? highest : null;
    this._counts[count] = this._counts.TryGetValue(count, out var before) ? before is { } a && most is { } b ? Math.Max(a, b) : null : most;
  }

  /// <summary>The most a count of a shift can be; <see langword="null"/> where it may be below zero or nothing is known.</summary>
  /// <param name="count">The count.</param>
  public long? MostOf(IrExpr count) => this._counts.GetValueOrDefault(count);

  /// <summary>The numbers a counter can be in the body of its loop and how many passes that are at most; <see langword="null"/> where that is not known.</summary>
  /// <param name="loop">The loop.</param>
  /// <param name="counter">The counter.</param>
  /// <param name="start">What the counter is in front of the loop.</param>
  public (long Least, long Most, long Passes)? Of(IrFor loop, IrLocal counter, BigInteger start) {
    if (CppCounters.StepOf(loop.Step.Statements[0]) is not { Amount: { } amount, IsUp: var isUp } || Number(amount) is not (> 0 and <= 64 and var step) || BigInteger.Abs(start) >= Limit
      // A narrow counter wraps around, and one without a sign is never below zero.
      || !(counter.Type.Kind == IrTypeKind.F64 || counter.Type is { IsInteger: true, Bits: >= 32 } type && (isUp || type.IsSigned))
      || loop.Body.Statements.Prepend(new IrExprStmt(loop.Condition)).Any(statement => CppCounters.Writes(statement, counter)))
      return null;

    var first = (long)start;
    if (this.EndOf(loop.Condition, counter, isUp) is not { } end)
      return null;

    // The steps after the first pass; a loop that ends before it has no pass, for which one is not too few.
    var steps = Math.Max(0, isUp ? end - first : first - end) / step;
    return isUp ? (first, first + steps * step, steps + 1) : (first - steps * step, first, steps + 1);
  }

  /// <summary>Enters the body of a loop.</summary>
  /// <param name="counter">The counter.</param>
  /// <param name="range">The numbers it can be there.</param>
  public void Enter(IrLocal counter, (long Least, long Most) range) => this._counters[counter] = range;

  /// <summary>Leaves the body of a loop.</summary>
  /// <param name="counter">The counter.</param>
  public void Leave(IrLocal counter) => this._counters.Remove(counter);

  /// <summary>The last number of a counter with which a condition holds.</summary>
  private long? EndOf(IrExpr condition, IrLocal counter, bool isUp) => condition switch {
    IrBinary { Op: IrBinaryOp.LogicalAnd } both => (this.EndOf(both.Left, counter, isUp), this.EndOf(both.Right, counter, isUp)) switch {
      ( { } a, { } b) => isUp ? Math.Min(a, b) : Math.Max(a, b),
      var (a, b) => a ?? b
    },
    IrBinary { Op: IrBinaryOp.Less or IrBinaryOp.LessOrEqual } below when isUp && IsCounter(below.Left, counter) => this.MostBelow(below.Right) is { } most ? below.Op == IrBinaryOp.Less ? most - 1 : most : null,
    IrBinary { Op: IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual } above when !isUp && IsCounter(above.Left, counter) => Number(above.Right) is { } least ? above.Op == IrBinaryOp.Greater ? least + 1 : least : null,
    _ => null
  };

  /// <summary>A number the end of a loop is never above: a constant, or the smaller of one and anything.</summary>
  private long? MostBelow(IrExpr end) => end switch {
    IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [var left, var right] } => (this.MostBelow(left), this.MostBelow(right)) switch {
      ( { } a, { } b) => Math.Min(a, b),
      var (a, b) => a ?? b
    },
    // What wraps around may be above it again.
    IrConvert { Operand: not IrConst and var operand } conversion when conversion.Type.Kind == IrTypeKind.F64 || conversion.Contract != IrConversion.Wrap
      || operand.Type is { IsInteger: true, Bits: var bits } && conversion.Type.IsSigned && (conversion.Type.Bits > bits || conversion.Type.Bits == bits && operand.Type.IsSigned) => this.MostBelow(operand),
    _ => Number(end)
  };

  private static bool IsCounter(IrExpr value, IrLocal counter) => value is IrLocalRef { Local: var local } && local == counter
    || value is IrConvert { Operand: { Type: var from } operand, Type: var to } && (to.IsFloat || from.IsInteger && to.IsInteger && to.IsSigned && to.Bits >= from.Bits) && IsCounter(operand, counter);

  private (long Least, long Most)? RangeOf(IrExpr value) {
    var range = value switch {
      IrLocalRef { Local: var local } => this._counters.TryGetValue(local, out var known) ? known : null,
      IrConvert { Operand: var operand } => this.RangeOf(operand),
      IrCall { Arguments: [var argument] } call when this._givesBack(call) => this.RangeOf(argument),
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.AddChecked } sum when this.RangeOf(sum.Left) is var (a, b) && this.RangeOf(sum.Right) is var (c, d) => (a + c, b + d),
      IrBinary { Op: IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked } difference when this.RangeOf(difference.Left) is var (a, b) && this.RangeOf(difference.Right) is var (c, d) => (a - d, b - c),
      // A product with a constant, or of two counters that are not below zero.
      IrBinary { Op: IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked } product when this.RangeOf(product.Left) is ( >= 0 and var a, var b) && this.RangeOf(product.Right) is ( >= 0 and var c, var d) => (a * c, b * d),
      _ => Number(value) is { } number ? (number, number) : ((long, long)?)null
    };
    return range is var (least, most) && Fits(value.Type, least, most) ? range : null;
  }

  /// <summary>Whether a type holds each number of a range; a <c>double</c> and an integer of any size hold all below <see cref="Limit"/>, and every number has those of seven bits.</summary>
  private static bool Fits(IrType type, long least, long most) => least > -Limit && most < Limit
    && (type.IsBigInt || type.Kind == IrTypeKind.F64 || type is { IsInteger: true, Bits: >= 32 } && (type.IsSigned || least >= 0) || least >= 0 && most <= sbyte.MaxValue);

  /// <summary>The whole number a constant is.</summary>
  /// <param name="value">The expression.</param>
  public static long? Number(IrExpr value) => value switch {
    IrConst { Type: { IsInteger: true, IsEnum: false } type } constant when IrBigInts.Of(type, constant.Value) is var number && BigInteger.Abs(number) < Limit => (long)number,
    IrConst { Type.Kind: IrTypeKind.F64 } constant when BitConverter.Int64BitsToDouble(constant.Value) is var number && number == Math.Truncate(number) && Math.Abs(number) < Limit => (long)number,
    IrBigConst { Value: var number } when BigInteger.Abs(number) < Limit => (long)number,
    IrConvert { Operand: IrConst or IrBigConst } conversion when Number(conversion.Operand) is { } number && Fits(conversion.Type, number, number) => number,
    _ => null
  };

}
