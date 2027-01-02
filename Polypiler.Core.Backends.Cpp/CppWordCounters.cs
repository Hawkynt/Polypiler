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

  /// <summary>The counters of the loops around that only go up from a number that is not below zero, whatever they end at.</summary>
  private readonly HashSet<IrLocal> _rising = [];

  /// <summary>The numbers the one value a variable is given can be, where it is given it.</summary>
  private readonly Dictionary<IrLocal, (long Least, long Most)> _held = [];

  private readonly Dictionary<IrExpr, long?> _counts = new(ReferenceEqualityComparer.Instance);

  private readonly Func<IrCall, bool> _givesBack;

  /// <summary>The values the variables of the function that is looked at are given, for those of which its statements show every write.</summary>
  private Dictionary<IrLocal, List<IrExpr>> _given = [];

  /// <summary>The numbers the parameters of the function that is looked at can be.</summary>
  private Dictionary<IrLocal, (long Least, long Most)> _parameters = [];

  /// <summary>Knows no counter yet.</summary>
  /// <param name="givesBack">Whether a call gives back its argument, or throws where that has a fraction.</param>
  public CppWordCounters(Func<IrCall, bool> givesBack) => this._givesBack = givesBack;

  /// <summary>Begins with a function.</summary>
  /// <param name="function">The function.</param>
  /// <param name="hidden">The variables something else than its statements reads or writes.</param>
  /// <param name="arguments">The numbers each of its parameters is given, <see langword="null"/> for one that is not known; none where not every call is.</param>
  public void Begin(IrFunction function, IReadOnlySet<IrLocal> hidden, IReadOnlyList<(long Least, long Most)?> arguments) {
    var writes = IrBodies.Writes(function.Body);
    this._parameters = function.Parameters.Zip(arguments).Where(pair => pair.Second is not null && !hidden.Contains(pair.First) && !writes.ContainsKey(pair.First)).ToDictionary(pair => pair.First, pair => pair.Second!.Value);
    this._given = [];
    this._held.Clear();
    foreach (var writing in IrBodies.Statements(function.Body).Where(statement => statement is IrDeclare or IrAssign).GroupBy(statement => statement is IrDeclare declaration ? declaration.Local : ((IrAssign)statement).Local)) {
      var values = writing.Select(statement => statement is IrDeclare declaration ? declaration.Initializer : ((IrAssign)statement).Value).ToList();
      if (!hidden.Contains(writing.Key) && !function.Parameters.Contains(writing.Key) && !values.Contains(null) && writes.GetValueOrDefault(writing.Key) == writing.Count(statement => statement is IrAssign))
        this._given[writing.Key] = values!;
    }
  }

  /// <summary>
  /// The numbers the parameters of some functions are given, where every call gives a constant, as <c>getByte(x, 3)</c> does.
  /// </summary>
  /// <param name="functions">The functions of which every call is known.</param>
  /// <param name="calls">Every call of the module, with the name of its function.</param>
  public static Dictionary<string, (long Least, long Most)?[]> Arguments(IReadOnlyDictionary<string, IrFunction> functions, IEnumerable<(string Function, IrExpr Call)> calls) {
    var given = new Dictionary<string, (long Least, long Most)?[]>(StringComparer.Ordinal);
    foreach (var (name, call) in calls.Where(call => functions.ContainsKey(call.Function))) {
      var numbers = IrTree.Operands(call).Select(Number).Select(number => number is { } value ? (value, value) : ((long Least, long Most)?)null).ToArray();
      given[name] = given.TryGetValue(name, out var before) ? [.. before.Zip(numbers, (one, other) => one is var (a, b) && other is var (c, d) ? (Math.Min(a, c), Math.Max(b, d)) : ((long, long)?)null)] : numbers;
    }

    return given;
  }

  /// <summary>Notes what a variable holds from here on, where this is the one value it is given.</summary>
  /// <param name="local">The variable.</param>
  /// <param name="value">The value.</param>
  public void Hold(IrLocal local, IrExpr value) {
    if (this._given.TryGetValue(local, out var values) && values.Count == 1 && this.RangeOf(value) is { } range)
      this._held[local] = range;
  }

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
    // A narrow counter wraps around, and one without a sign is never below zero.
    if (CppCounters.StepOf(loop.Step.Statements[0]) is not { Amount: { } amount, IsUp: var isUp } || Number(amount) is not (> 0 and <= 64 and var step) || BigInteger.Abs(start) >= Limit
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

  /// <summary>Whether a counter is never below what it is in front of its loop: it goes up, does not wrap around, and nothing but the step writes it. A narrow counter is computed in an int and may wrap around.</summary>
  /// <param name="loop">The loop.</param>
  /// <param name="counter">The counter.</param>
  public static bool Rises(IrFor loop, IrLocal counter) => CppCounters.StepOf(loop.Step.Statements[0]) is { IsUp: true, Amount: { } amount } step && Number(amount) > 0
    && (counter.Type.Kind == IrTypeKind.F64 ? !loop.Body.Statements.Prepend(new IrExprStmt(loop.Condition)).Any(statement => CppCounters.Writes(statement, counter))
      : counter.Type.Bits >= 32 && CppCounters.Fits(step, loop.Condition, loop.Body.Statements));

  /// <summary>Enters the body of a loop whose counter <see cref="Rises"/> from a number that is not below zero.</summary>
  /// <param name="counter">The counter.</param>
  public void Enter(IrLocal counter) => this._rising.Add(counter);

  /// <summary>Enters the body of a loop.</summary>
  /// <param name="counter">The counter.</param>
  /// <param name="range">The numbers it can be there.</param>
  public void Enter(IrLocal counter, (long Least, long Most) range) => this._counters[counter] = range;

  /// <summary>Leaves the body of a loop.</summary>
  /// <param name="counter">The counter.</param>
  public void Leave(IrLocal counter) {
    this._counters.Remove(counter);
    this._rising.Remove(counter);
  }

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

  /// <summary>A number the end of a loop is never above: a constant, the smaller of one and anything, or a variable that is only given such.</summary>
  private long? MostBelow(IrExpr end) => end switch {
    IrLocalRef { Local: var local } when this._given.Remove(local, out var values) => this.MostGiven(local, values),
    IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [var left, var right] } => (this.MostBelow(left), this.MostBelow(right)) switch {
      ( { } a, { } b) => Math.Min(a, b),
      var (a, b) => a ?? b
    },
    // What wraps around may be above it again.
    IrConvert { Operand: not IrConst and var operand } conversion when conversion.Type.Kind == IrTypeKind.F64 || conversion.Contract != IrConversion.Wrap
      || operand.Type is { IsInteger: true, Bits: var bits } && conversion.Type.IsSigned && (conversion.Type.Bits > bits || conversion.Type.Bits == bits && operand.Type.IsSigned) => this.MostBelow(operand),
    _ => Number(end)
  };

  /// <summary>A number none of the values of a variable is above, which is not looked into again on the way.</summary>
  private long? MostGiven(IrLocal local, List<IrExpr> values) {
    var ends = values.Select(this.MostBelow).ToList();
    this._given[local] = values;
    return ends.Contains(null) ? null : ends.Max();
  }

  private static bool IsCounter(IrExpr value, IrLocal counter) => value is IrLocalRef { Local: var local } && local == counter
    || value is IrConvert { Operand: { Type: var from } operand, Type: var to } && (to.IsFloat || from.IsInteger && to.IsInteger && to.IsSigned && to.Bits >= from.Bits) && IsCounter(operand, counter);

  private (long Least, long Most)? RangeOf(IrExpr value) {
    var range = value switch {
      IrLocalRef { Local: var local } => this._counters.TryGetValue(local, out var known) || this._parameters.TryGetValue(local, out known) || this._held.TryGetValue(local, out known) ? known : null,
      IrConvert { Operand: var operand } => this.RangeOf(operand),
      IrCall { Arguments: [var argument] } call when this._givesBack(call) => this.RangeOf(argument),
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.AddChecked } sum when this.RangeOf(sum.Left) is var (a, b) && this.RangeOf(sum.Right) is var (c, d) => (a + c, b + d),
      IrBinary { Op: IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked } difference when this.RangeOf(difference.Left) is var (a, b) && this.RangeOf(difference.Right) is var (c, d) => (a - d, b - c),
      // A product with a constant, or of two counters that are not below zero.
      IrBinary { Op: IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked } product when this.RangeOf(product.Left) is ( >= 0 and var a, var b) && this.RangeOf(product.Right) is ( >= 0 and var c, var d) => (a * c, b * d),
      // (i % 8) * 8 and (i & 7) * 8: the sign of a remainder is the dividend's, a mask leaves none.
      IrBinary { Op: IrBinaryOp.Remainder } remainder when this.RangeOf(remainder.Left) is ( >= 0, var b) && this.RangeOf(remainder.Right) is ( > 0, var d) => (0, Math.Min(b, d - 1)),
      IrBinary { Op: IrBinaryOp.Remainder } remainder when this.IsNotNegative(remainder.Left) && this.RangeOf(remainder.Right) is ( > 0, var d) => (0, d - 1),
      IrBinary { Op: IrBinaryOp.And } mask when (Number(mask.Right) ?? Number(mask.Left)) is >= 0 and var bits => (0, bits),
      _ => Number(value) is { } number ? (number, number) : ((long, long)?)null
    };
    return range is var (least, most) && Fits(value.Type, least, most) ? range : null;
  }

  /// <summary>Whether a value is known not to be below zero, however large it can be.</summary>
  private bool IsNotNegative(IrExpr value) => value switch {
    IrArrayLength or IrCollection { Op: IrCollectionOp.ListCount } or { Type: { IsInteger: true, IsEnum: false, IsSigned: false } } => true,
    IrLocalRef { Local: var local } => this._rising.Contains(local),
    IrConvert { Operand: { Type: var from } operand, Type: var to } => (to.Kind == IrTypeKind.F64 || from.IsInteger && to.IsInteger && (to.Bits > from.Bits || to.Bits == from.Bits && from.IsSigned)) && this.IsNotNegative(operand),
    IrCall { Arguments: [var argument] } call when this._givesBack(call) => this.IsNotNegative(argument),
    _ => false
  };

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
