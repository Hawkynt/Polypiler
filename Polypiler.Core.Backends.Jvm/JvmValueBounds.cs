using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The largest value an integer expression of a method can have, where it can never be negative (#3133). The JVM knows
/// signed integers only: an unsigned operation, a mask and the check of a quotient are needed where an operand may use
/// the sign bit, and these bounds say where it does not. They hold in the whole method, whatever path runs: one of an
/// expression follows from its operands, one of a local from every value written to it, under the conditions of the
/// loops and branches the write stands in (#3687).
/// </summary>
internal sealed class JvmValueBounds {

  /// <summary>What the bound of a local is rounded up to, so that a loop that raises it ends after a few passes.</summary>
  private static readonly ulong[] _steps = [0, 1, 127, 255, 32_767, 65_535, int.MaxValue, uint.MaxValue, long.MaxValue, ulong.MaxValue];

  private readonly Dictionary<IrLocal, ulong?> _locals = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrExpr, ulong?>? _known;

  /// <summary>The conditions that hold where the value is written that is computed; none once the locals are known.</summary>
  private IReadOnlyList<Limit> _limits = [];

  /// <summary>The bounds where no method declares a local: every variable has the one of its type.</summary>
  public JvmValueBounds() => this._known = new(ReferenceEqualityComparer.Instance);

  /// <summary>The bounds of the expressions of a method.</summary>
  /// <param name="body">The body of the method.</param>
  /// <param name="isOwn">Whether only this body writes a local: no closure captures it and no reference leads to it.</param>
  public JvmValueBounds(IrStmt body, Func<IrLocal, bool> isOwn) {
    var writes = new Writes();
    writes.Visit(body, []);
    // A parameter has no declaration: its first value comes from the caller.
    foreach (var local in writes.Declared)
      if (local.Type.Integral.IsInteger && !writes.Stepped.Contains(local) && isOwn(local))
        this._locals[local] = 0;

    // From no value at all upwards, until every write stays within the bound of its local.
    bool raised;
    do {
      raised = false;
      foreach (var (local, value, limits) in writes.Values)
        if (this._locals.TryGetValue(local, out var bound) && bound is { } known) {
          this._limits = limits;
          var written = this.Compute(value);
          if (written <= known)
            continue;

          this._locals[local] = written is { } above ? _steps.First(step => step >= above) : null;
          raised = true;
        }
    } while (raised);

    this._limits = [];
    this._known = new(ReferenceEqualityComparer.Instance);
  }

  /// <summary>The largest value of an integer or boolean; <see langword="null"/> where it may be negative, or is no such value.</summary>
  /// <param name="expression">An expression of the method.</param>
  /// <returns>The bound.</returns>
  public ulong? Of(IrExpr expression) {
    if (this._known is not { } known)
      return this.Compute(expression);

    if (!known.TryGetValue(expression, out var bound))
      known[expression] = bound = this.Compute(expression);

    return bound;
  }

  /// <summary>Whether the sign bit of the <c>int</c> or <c>long</c> an integer is on the JVM is never set.</summary>
  /// <param name="expression">An expression of the method.</param>
  /// <returns><see langword="true"/> when it is an integer that reads the same signed and unsigned.</returns>
  public bool IsNeverNegative(IrExpr expression) => this.Of(expression) <= (expression.Type.Integral.IsLong ? long.MaxValue : (ulong)int.MaxValue);

  /// <summary>
  /// The smallest and the largest value of an integer, which may be negative (#3731): 0 and <see cref="Of"/> where that
  /// knows a bound, else what follows from the operands, else the ends of the type.
  /// </summary>
  /// <param name="expression">An integer expression of the method.</param>
  /// <returns>Both values, which the expression never leaves.</returns>
  public (Int128 Min, Int128 Max) Range(IrExpr expression) {
    if (this.Of(expression) is { } bound)
      return (expression is IrConst ? bound : 0, bound);

    var type = expression.Type.Integral;
    (Int128 Min, Int128 Max) ends = (IrOperators.Minimum(type), IrOperators.Maximum(type));
    (Int128 Min, Int128 Max) range = expression switch {
      IrConst constant => (constant.Value, constant.Value),
      IrConvert { Operand.Type.Integral.IsInteger: true } convert => this.Range(convert.Operand),
      IrUnary { Op: IrUnaryOp.Negate } negation when this.Range(negation.Operand) is var (min, max) => (-max, -min),
      IrConditional choice when (this.Range(choice.WhenTrue), this.Range(choice.WhenFalse)) is var (yes, no) => (Int128.Min(yes.Min, no.Min), Int128.Max(yes.Max, no.Max)),
      IrBinary binary => this.Range(binary) ?? ends,
      _ => ends
    };
    // What may leave the type wraps around to any of its values.
    return range.Min >= ends.Min && range.Max <= ends.Max ? range : ends;
  }

  /// <summary>What an operator gives before it wraps around; <see langword="null"/> where no rule says so.</summary>
  private (Int128 Min, Int128 Max)? Range(IrBinary binary) {
    if (binary is { Op: IrBinaryOp.ShiftRight, Right: IrConst { Value: var amount } }) {
      var (low, high) = this.Range(binary.Left);
      var count = (int)amount & (binary.Type.Integral.Bits - 1);
      return (low >> count, high >> count);
    }

    if (binary.Op is not (IrBinaryOp.Add or IrBinaryOp.AddChecked or IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked
      or IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked or IrBinaryOp.Divide or IrBinaryOp.Remainder))
      return null;

    var (left, right) = (this.Range(binary.Left), this.Range(binary.Right));
    switch (binary.Op) {
      case IrBinaryOp.Add or IrBinaryOp.AddChecked:
        return (left.Min + right.Min, left.Max + right.Max);
      case IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked:
        return (left.Min - right.Max, left.Max - right.Min);
      case IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked:
        return Around(left.Min * right.Min, left.Min * right.Max, left.Max * right.Min, left.Max * right.Max);
      case IrBinaryOp.Divide:
        return right.Min == right.Max && right.Min != 0 ? Around(left.Min / right.Min, left.Max / right.Min) : null;
      default:
        // The remainder has the sign of the dividend and is smaller than the divisor; one by 0 has no value.
        var largest = Int128.Max(Int128.Max(Int128.Abs(right.Min), Int128.Abs(right.Max)) - 1, 0);
        return (Int128.Clamp(left.Min, -largest, 0), Int128.Clamp(left.Max, 0, largest));
    }
  }

  private static (Int128 Min, Int128 Max) Around(params ReadOnlySpan<Int128> values) {
    var (min, max) = (values[0], values[0]);
    foreach (var value in values)
      (min, max) = (Int128.Min(min, value), Int128.Max(max, value));

    return (min, max);
  }

  /// <summary>Whether a type holds every value an integer can have.</summary>
  /// <param name="expression">An integer expression of the method.</param>
  /// <param name="type">An integer type.</param>
  /// <returns><see langword="true"/> when a conversion to the type keeps the value.</returns>
  public bool Fits(IrExpr expression, IrType type) {
    var (min, max) = this.Range(expression);
    return min >= IrOperators.Minimum(type) && max <= IrOperators.Maximum(type);
  }

  /// <summary>The bound of a type: its maximum when it is unsigned, none when it is signed or no integer.</summary>
  private static ulong? OfType(IrType type) => type.Integral switch {
    { IsInteger: true, IsSigned: false } integer => (ulong)IrOperators.Maximum(integer),
    var other when other == IrType.Bool => 1,
    _ => null
  };

  private ulong? Compute(IrExpr expression) => expression switch {
    IrConst constant when OfConstant(constant.Type.Integral, constant.Value) is { } value => value,
    IrConstRef { Constant: { Type.Integral.IsInteger: true } constant } when OfConstant(constant.Type.Integral, constant.Values[0]) is { } value => value,
    IrLocalRef { Local: var local } when this._locals.TryGetValue(local, out var bound) => this.Limited(local, bound),
    IrArrayLength
      or IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.ViewLength }
      or IrCollection { Op: IrCollectionOp.ListCount or IrCollectionOp.MapCount or IrCollectionOp.SetCount } => int.MaxValue,
    IrBind bind => this.Of(bind.Value),
    IrConditional choice => this.Of(choice.WhenTrue) is { } whenTrue && this.Of(choice.WhenFalse) is { } whenFalse ? Math.Max(whenTrue, whenFalse) : null,
    IrConvert { Operand.Type.Integral.IsInteger: true, Type.Integral.IsInteger: true } convert => Fit(this.Of(convert.Operand), convert.Type),
    IrBinary { Type.Integral.IsInteger: true } binary => this.Compute(binary),
    _ => OfType(expression.Type)
  };

  /// <summary>The bound of a local where a value is written: the conditions around that place may give a smaller one.</summary>
  private ulong? Limited(IrLocal local, ulong? bound) {
    if (bound is not { } known || this._limits.Count == 0)
      return bound;

    // What a local is compared with is bounded without the conditions: two locals may limit each other.
    var limits = this._limits;
    this._limits = [];
    foreach (var limit in limits)
      if (limit.Local == local) {
        var largest = this.Largest(limit.Bound);
        known = Math.Min(known, limit.IsStrict && largest > 0 ? largest - 1 : largest);
      }

    this._limits = limits;
    return known;
  }

  /// <summary>The largest value of an integer, which may be negative: the one of its type where nothing else is known.</summary>
  private ulong Largest(IrExpr expression) => this.Of(expression) ?? (ulong)IrOperators.Maximum(Unwidened(expression).Type.Integral);

  /// <summary>The expression a conversion takes its value from without a change.</summary>
  private static IrExpr Unwidened(IrExpr expression) {
    while (expression is IrConvert { Operand.Type.Integral: { IsInteger: true } from, Type.Integral: { IsInteger: true } to } convert && IrOperators.Contains(to, from))
      expression = convert.Operand;

    return expression;
  }

  /// <summary>A constant that is no negative number and no bits of a floating-point one.</summary>
  private static ulong? OfConstant(IrType type, long value) => (type.IsInteger || type == IrType.Bool) && (value >= 0 || type == IrType.U64) ? (ulong)value : null;

  /// <summary>A bound the type can hold; the one of the type where the value may wrap around or be negative.</summary>
  private static ulong? Fit(UInt128? bound, IrType type) => bound is { } value && value <= (UInt128)IrOperators.Maximum(type.Integral) ? (ulong)value : OfType(type);

  private ulong? Compute(IrBinary binary) {
    var type = binary.Type.Integral;
    var (left, right) = (this.Of(binary.Left), this.Of(binary.Right));
    // The JVM takes the lowest five or six bits of a count (JVMS §6.5 ishl, lshl), as the IR does.
    var count = binary.Right is IrConst { Value: var amount } ? (int)amount & (type.Bits - 1) : (int?)null;
    switch (binary.Op) {
      case IrBinaryOp.And:
        return left < right ? left : right ?? left;
      case IrBinaryOp.Or or IrBinaryOp.Xor when left is { } a && right is { } b:
        return ulong.MaxValue >> BitOperations.LeadingZeroCount(a | b | 1);
      case IrBinaryOp.ShiftLeft when count is { } by:
        return Fit((UInt128?)left << by, type);
      case IrBinaryOp.ShiftRight when left is { } value:
        return value >> (count ?? 0);
      case IrBinaryOp.ShiftRightLogical:
        return Fit((left ?? ulong.MaxValue >> (64 - type.Bits)) >> (count ?? 0), type);
      case IrBinaryOp.Add or IrBinaryOp.AddChecked:
        return Fit((UInt128?)left + right, type);
      case IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked:
        return Fit((UInt128?)left * right, type);
      case IrBinaryOp.Divide when left is { } dividend && right is not null:
        return binary.Right is IrConst { Value: not 0 } ? dividend / right : dividend;
      case IrBinaryOp.Remainder when left is { } dividend:
        // The remainder has the sign of the dividend.
        return binary.Right is IrConst { Value: not 0 } && right is { } divisor ? Math.Min(dividend, divisor - 1) : dividend;
      default:
        return OfType(type);
    }
  }

  /// <summary>What a condition that holds says of a local: it is at most another integer, or below it.</summary>
  /// <param name="Local">The local.</param>
  /// <param name="Bound">The integer it is compared with.</param>
  /// <param name="IsStrict">Whether the two are never equal.</param>
  private sealed record Limit(IrLocal Local, IrExpr Bound, bool IsStrict);

  /// <summary>Every write of a local in a method, in the lambdas it calls or makes too.</summary>
  private sealed class Writes {

    /// <summary>The locals declared or bound, which have no value before.</summary>
    public HashSet<IrLocal> Declared { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The locals that get a value no expression stands for: a step in an expression, or the element of a loop.</summary>
    public HashSet<IrLocal> Stepped { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The locals, the values written to them and what holds there.</summary>
    public List<(IrLocal Local, IrExpr Value, IReadOnlyList<Limit> Limits)> Values { get; } = [];

    /// <summary>Collects the writes of a statement.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="limits">What holds in front of it.</param>
    public void Visit(IrStmt statement, IReadOnlyList<Limit> limits) {
      switch (statement) {
        case IrBlock block:
          this.VisitAll(block.Statements, limits);
          return;
        case IrIf branch:
          this.Visit(branch.Condition);
          limits = Without(limits, Of(branch.Condition));
          this.Visit(branch.Then, With(limits, branch.Condition));
          if (branch.Else is { } otherwise)
            this.Visit(otherwise, limits);
          return;
        case IrWhile loop:
          this.Visit(loop.Condition);
          // What the loop writes has another value in front of its next pass.
          this.Visit(loop.Body, With(Without(limits, Of(loop)), loop.Condition));
          return;
        case IrFor loop:
          this.Visit(loop.Condition);
          var pass = With(Without(limits, Of(loop)), loop.Condition);
          this.Visit(loop.Body, pass);
          this.Visit(loop.Step, Without(pass, Of(loop.Body)));
          return;
        case IrDeclare declare:
          this.Declared.Add(declare.Local);
          if (declare.Initializer is { } first)
            this.Write(declare.Local, first, limits);
          break;
        case IrAssign assign:
          this.Write(assign.Local, assign.Value, limits);
          break;
        case IrExprStmt { Expression: IrStep { Target: IrLocalRef target, Increment: true } }:
          this.Write(target.Local, new IrBinary(IrBinaryOp.Add, target, new IrConst(target.Type, 1)), limits);
          return;
        case IrForEachCollection loop:
          this.Stepped.UnionWith(new[] { loop.Element, loop.Value }.OfType<IrLocal>());
          break;
        case IrForEachSequence loop:
          this.Stepped.Add(loop.Element);
          break;
      }

      foreach (var expression in IrTree.Expressions(statement))
        this.Visit(expression);
      // Whether the statements inside run, how often and after which of each other is not looked at.
      limits = Without(limits, Of(statement));
      foreach (var inner in JvmEmitter.Nested(statement))
        this.Visit(inner, limits);
    }

    private void VisitAll(IReadOnlyList<IrStmt> statements, IReadOnlyList<Limit> limits) {
      foreach (var statement in statements) {
        this.Visit(statement, limits);
        limits = Without(limits, Of(statement));
      }
    }

    private void Write(IrLocal local, IrExpr value, IReadOnlyList<Limit> limits) => this.Values.Add((local, value, Without(limits, Of(value))));

    private void Visit(IrExpr expression) {
      switch (expression) {
        case IrBind bind:
          this.Declared.Add(bind.Local);
          this.Write(bind.Local, bind.Value, []);
          break;
        case IrStep { Target: IrLocalRef target }:
          this.Stepped.Add(target.Local);
          break;
        case IrLambda lambda:
          this.Visit(lambda.Body, []);
          break;
      }

      foreach (var operand in IrTree.Operands(expression))
        this.Visit(operand);
    }

    /// <summary>The locals a statement writes, whatever is inside of it.</summary>
    private static HashSet<IrLocal> Of(IrStmt statement) {
      var written = new HashSet<IrLocal>(ReferenceEqualityComparer.Instance);
      Collect(statement, written);
      return written;
    }

    /// <summary>The locals an expression writes.</summary>
    private static HashSet<IrLocal> Of(IrExpr expression) {
      var written = new HashSet<IrLocal>(ReferenceEqualityComparer.Instance);
      Collect(expression, written);
      return written;
    }

    private static void Collect(IrStmt statement, HashSet<IrLocal> written) {
      written.UnionWith(statement switch {
        IrDeclare declare => [declare.Local],
        IrAssign assign => [assign.Local],
        IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
        IrForEachSequence loop => [loop.Element],
        _ => Array.Empty<IrLocal>()
      });
      foreach (var expression in IrTree.Expressions(statement))
        Collect(expression, written);
      foreach (var inner in JvmEmitter.Nested(statement))
        Collect(inner, written);
    }

    private static void Collect(IrExpr expression, HashSet<IrLocal> written) {
      switch (expression) {
        case IrBind bind:
          written.Add(bind.Local);
          break;
        case IrStep { Target: IrLocalRef target }:
          written.Add(target.Local);
          break;
        case IrLambda lambda:
          Collect(lambda.Body, written);
          break;
      }

      foreach (var operand in IrTree.Operands(expression))
        Collect(operand, written);
    }

    private static IReadOnlyList<Limit> Without(IReadOnlyList<Limit> limits, HashSet<IrLocal> written)
      => [.. limits.Where(limit => !written.Contains(limit.Local))];

    /// <summary>What holds behind a condition that is true; nothing of a local the condition itself writes.</summary>
    private static IReadOnlyList<Limit> With(IReadOnlyList<Limit> limits, IrExpr condition) => [.. limits, .. Without([.. Limits(condition)], Of(condition))];

    private static IEnumerable<Limit> Limits(IrExpr condition) => condition switch {
      IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.And } both => Limits(both.Left).Concat(Limits(both.Right)),
      IrBinary { Op: IrBinaryOp.Less or IrBinaryOp.LessOrEqual } below => Limits(below.Left, below.Right, below.Op == IrBinaryOp.Less),
      IrBinary { Op: IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual } above => Limits(above.Right, above.Left, above.Op == IrBinaryOp.Greater),
      _ => []
    };

    private static IEnumerable<Limit> Limits(IrExpr low, IrExpr high, bool isStrict)
      => high.Type.Integral.IsInteger && Unwidened(low) is IrLocalRef { Local: var local } ? [new(local, high, isStrict)] : [];

  }

}
