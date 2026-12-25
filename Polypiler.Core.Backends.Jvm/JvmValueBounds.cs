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
/// expression follows from its operands, one of a local from every value written to it.
/// </summary>
internal sealed class JvmValueBounds {

  /// <summary>What the bound of a local is rounded up to, so that a loop that raises it ends after a few passes.</summary>
  private static readonly ulong[] _steps = [0, 1, 127, 255, 32_767, 65_535, int.MaxValue, uint.MaxValue, long.MaxValue, ulong.MaxValue];

  private readonly Dictionary<IrLocal, ulong?> _locals = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrExpr, ulong?>? _known;

  /// <summary>The bounds where no method declares a local: every variable has the one of its type.</summary>
  public JvmValueBounds() => this._known = new(ReferenceEqualityComparer.Instance);

  /// <summary>The bounds of the expressions of a method.</summary>
  /// <param name="body">The body of the method.</param>
  /// <param name="isOwn">Whether only this body writes a local: no closure captures it and no reference leads to it.</param>
  public JvmValueBounds(IrStmt body, Func<IrLocal, bool> isOwn) {
    var writes = new Writes();
    writes.Visit(body);
    // A parameter has no declaration: its first value comes from the caller.
    foreach (var local in writes.Declared)
      if (local.Type.Integral.IsInteger && !writes.Stepped.Contains(local) && isOwn(local))
        this._locals[local] = 0;

    // From no value at all upwards, until every write stays within the bound of its local.
    bool raised;
    do {
      raised = false;
      foreach (var (local, value) in writes.Values)
        if (this._locals.TryGetValue(local, out var bound) && bound is { } known) {
          var written = this.Compute(value);
          if (written <= known)
            continue;

          this._locals[local] = written is { } above ? _steps.First(step => step >= above) : null;
          raised = true;
        }
    } while (raised);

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

  /// <summary>The bound of a type: its maximum when it is unsigned, none when it is signed or no integer.</summary>
  private static ulong? OfType(IrType type) => type.Integral switch {
    { IsInteger: true, IsSigned: false } integer => (ulong)IrOperators.Maximum(integer),
    var other when other == IrType.Bool => 1,
    _ => null
  };

  private ulong? Compute(IrExpr expression) => expression switch {
    IrConst constant when OfConstant(constant.Type.Integral, constant.Value) is { } value => value,
    IrConstRef { Constant: { Type.Integral.IsInteger: true } constant } when OfConstant(constant.Type.Integral, constant.Values[0]) is { } value => value,
    IrLocalRef { Local: var local } when this._locals.TryGetValue(local, out var bound) => bound,
    IrArrayLength
      or IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.ViewLength }
      or IrCollection { Op: IrCollectionOp.ListCount or IrCollectionOp.MapCount or IrCollectionOp.SetCount } => int.MaxValue,
    IrBind bind => this.Of(bind.Value),
    IrConditional choice => this.Of(choice.WhenTrue) is { } whenTrue && this.Of(choice.WhenFalse) is { } whenFalse ? Math.Max(whenTrue, whenFalse) : null,
    IrConvert { Operand.Type.Integral.IsInteger: true, Type.Integral.IsInteger: true } convert => Fit(this.Of(convert.Operand), convert.Type),
    IrBinary { Type.Integral.IsInteger: true } binary => this.Compute(binary),
    _ => OfType(expression.Type)
  };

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

  /// <summary>Every write of a local in a method, in the lambdas it calls or makes too.</summary>
  private sealed class Writes {

    /// <summary>The locals declared or bound, which have no value before.</summary>
    public HashSet<IrLocal> Declared { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The locals that get a value no expression stands for: a step, or the element of a loop.</summary>
    public HashSet<IrLocal> Stepped { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The locals and the values written to them.</summary>
    public List<(IrLocal Local, IrExpr Value)> Values { get; } = [];

    public void Visit(IrStmt statement) {
      switch (statement) {
        case IrDeclare declare:
          this.Declared.Add(declare.Local);
          if (declare.Initializer is { } first)
            this.Values.Add((declare.Local, first));
          break;
        case IrAssign assign:
          this.Values.Add((assign.Local, assign.Value));
          break;
        case IrForEachCollection loop:
          this.Stepped.UnionWith(new[] { loop.Element, loop.Value }.OfType<IrLocal>());
          break;
        case IrForEachSequence loop:
          this.Stepped.Add(loop.Element);
          break;
      }

      foreach (var expression in IrTree.Expressions(statement))
        this.Visit(expression);
      foreach (var inner in JvmEmitter.Nested(statement))
        this.Visit(inner);
    }

    private void Visit(IrExpr expression) {
      switch (expression) {
        case IrBind bind:
          this.Declared.Add(bind.Local);
          this.Values.Add((bind.Local, bind.Value));
          break;
        case IrStep { Target: IrLocalRef target }:
          this.Stepped.Add(target.Local);
          break;
        case IrLambda lambda:
          this.Visit(lambda.Body);
          break;
      }

      foreach (var operand in IrTree.Operands(expression))
        this.Visit(operand);
    }

  }

}
