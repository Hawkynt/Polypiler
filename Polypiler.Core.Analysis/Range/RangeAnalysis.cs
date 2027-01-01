using System;
using System.Linq;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Range;

/// <summary>
/// The intervals of the integer and truth variables of a function: the minimal range provider the
/// pointer provenance (#93) stands on, until the full range analysis (#94) replaces it. Constants are
/// exact; addition, subtraction and multiplication are exact while they stay within the type and the
/// whole type where they may wrap; a checked operation keeps what does not trap; a mask with a
/// non-negative operand, a remainder and a division by a positive divisor bound the result. The edges
/// of the comparisons <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&gt;=</c> and <c>==</c> with a variable
/// on either side narrow that variable; a comparison the ranges decide is decided.
/// </summary>
public sealed class RangeAnalysis : TreeDataflow<ValueRange>, IFactProvider<ValueRange>, IComparisonDecider {

  /// <summary>Prepares the analysis of a function; it runs on the first query.</summary>
  /// <param name="function">The function.</param>
  /// <param name="budget">The most statements the walk may visit.</param>
  public RangeAnalysis(IrFunction function, long budget = Constant.ConstantAnalysis.DefaultBudget) : base(function, budget) { }

  /// <inheritdoc/>
  public Truth Decide(IrExpr comparison, ProgramPoint point) {
    this.Layout.Check(comparison, point);
    return this.StateAt(point) is { } state ? this.Test(comparison, state) : Truth.Unknown;
  }

  /// <summary>
  /// The range of an expression a statement at a point evaluates, without the check that its variables
  /// are defined there: one bound by the statement itself, in its condition, is too.
  /// </summary>
  internal ValueRange RangeAt(IrExpr value, ProgramPoint point) => this.StateAt(point) is { } state ? this.Evaluate(value, state) : ValueRange.Unreachable;

  /// <inheritdoc/>
  protected override ValueRange Evaluate(IrExpr expression, FactState<ValueRange> state) {
    switch (expression) {
      case IrConst constant when constant.Type.IsInteger:
        return ValueRange.Of(IrOperators.Number(constant.Type, constant.Value));
      case IrConst constant when constant.Type.Representation == IrType.Bool:
        return ValueRange.Of(constant.Value);
      case IrLocalRef reference:
        return RangeDomain.Instance.Meet(state.Fact(reference.Local), ValueRange.Of(reference.Type));
      case IrBinary { Op: >= IrBinaryOp.Equal } or IrUnary { Op: IrUnaryOp.LogicalNot }:
        return this.Test(expression, state) switch {
          Truth.True => ValueRange.Of(1),
          Truth.False => ValueRange.Of(0),
          _ => new ValueRange(0, 1)
        };
      case IrBinary binary when binary.Type.IsInteger && binary.Left.Type == binary.Type:
        return this.Arithmetic(binary, this.Evaluate(binary.Left, state), this.Evaluate(binary.Right, state));
      case IrConvert conversion when conversion.Type.IsInteger:
        var operand = this.Evaluate(conversion.Operand, state);
        return ValueRange.Of(conversion.Type).Covers(operand) && (conversion.Operand.Type.IsInteger || conversion.Operand.Type.Representation == IrType.Bool) ? operand : ValueRange.Of(conversion.Type);
      case IrArrayLength:
        // No array holds more elements than an i32 counts.
        return new ValueRange(0, int.MaxValue);
      case IrConditional choice:
        return RangeDomain.Instance.Join(this.Evaluate(choice.WhenTrue, state), this.Evaluate(choice.WhenFalse, state));
      default:
        return ValueRange.Of(expression.Type);
    }
  }

  /// <inheritdoc/>
  protected override Truth Test(IrExpr condition, FactState<ValueRange> state) {
    switch (condition) {
      case IrUnary { Op: IrUnaryOp.LogicalNot } negation:
        return this.Test(negation.Operand, state) switch { Truth.True => Truth.False, Truth.False => Truth.True, _ => Truth.Unknown };
      case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } logical:
        var (left, right) = (this.Test(logical.Left, state), this.Test(logical.Right, state));
        var absorbing = logical.Op == IrBinaryOp.LogicalAnd ? Truth.False : Truth.True;
        return left == absorbing || right == absorbing ? absorbing
          : left != Truth.Unknown && right != Truth.Unknown ? (absorbing == Truth.False ? Truth.True : Truth.False)
          : Truth.Unknown;
      case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison when Ordered(comparison.Left.Type):
        return Compare(comparison.Op, this.Evaluate(comparison.Left, state), this.Evaluate(comparison.Right, state));
      case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual }:
        // Floating-point numbers are no ranges of this domain.
        return Truth.Unknown;
      default:
        var range = this.Evaluate(condition, state);
        return condition.Type.Representation != IrType.Bool || range.Min != range.Max ? Truth.Unknown : range.Min == 1 ? Truth.True : Truth.False;
    }
  }

  /// <inheritdoc/>
  protected override FactState<ValueRange> Refine(IrExpr condition, bool outcome, FactState<ValueRange> state, IrStmt branch) {
    switch (condition) {
      case IrLocalRef reference when reference.Type.Representation == IrType.Bool:
        return state.With(reference.Local, ValueRange.Of(outcome ? 1 : 0), [branch]);
      case IrUnary { Op: IrUnaryOp.LogicalNot } negation:
        return this.Refine(negation.Operand, !outcome, state, branch);
      case IrBinary { Op: IrBinaryOp.LogicalAnd } conjunction when outcome:
        return this.Refine(conjunction.Right, true, this.Refine(conjunction.Left, true, state, branch), branch);
      case IrBinary { Op: IrBinaryOp.LogicalOr } disjunction when !outcome:
        return this.Refine(disjunction.Right, false, this.Refine(disjunction.Left, false, state, branch), branch);
      case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison when Ordered(comparison.Left.Type):
        var op = outcome ? comparison.Op : Negated(comparison.Op);
        state = this.Bound(comparison.Left, op, comparison.Right, state, branch);
        return this.Bound(comparison.Right, Mirrored(op), comparison.Left, state, branch);
      default:
        return state;
    }
  }

  /// <summary>The state where <c>variable op value</c> holds: the variable's range narrowed by the value's.</summary>
  private FactState<ValueRange> Bound(IrExpr variable, IrBinaryOp op, IrExpr value, FactState<ValueRange> state, IrStmt branch) {
    if (variable is IrConvert test)
      return this.BoundUnsigned(test, op, value, state, branch);

    if (variable is not IrLocalRef reference)
      return state;

    var bound = this.Evaluate(value, state);
    var allowed = op switch {
      IrBinaryOp.Less => new ValueRange(Int128.MinValue, bound.Max - 1),
      IrBinaryOp.LessOrEqual => new ValueRange(Int128.MinValue, bound.Max),
      IrBinaryOp.Greater => new ValueRange(bound.Min + 1, Int128.MaxValue),
      IrBinaryOp.GreaterOrEqual => new ValueRange(bound.Min, Int128.MaxValue),
      IrBinaryOp.Equal => bound,
      // A value that is not the least or the greatest one leaves the rest.
      IrBinaryOp.NotEqual when bound.Min == bound.Max && this.Evaluate(variable, state) is var known =>
        known.Min == bound.Min ? new ValueRange(bound.Min + 1, Int128.MaxValue) : known.Max == bound.Max ? new ValueRange(Int128.MinValue, bound.Max - 1) : ValueRange.Unknown,
      _ => ValueRange.Unknown
    };
    if (bound.IsEmpty || allowed.IsUnknown)
      return state;

    var because = state.Because(reference.Local).Concat(IrTree.Nodes(value).OfType<IrLocalRef>().SelectMany(other => state.Because(other.Local))).Append(branch);
    return state.With(reference.Local, RangeDomain.Instance.Meet(this.Evaluate(variable, state), allowed), because);
  }

  /// <summary>
  /// The bound of a signed variable whose distance from a constant, read as an unsigned number, is at most another: the test
  /// of two bounds with one comparison, <c>(uint)(x - 5) &lt;= 4</c> for <c>x &gt;= 5 &amp;&amp; x &lt;= 9</c>.
  /// </summary>
  private FactState<ValueRange> BoundUnsigned(IrConvert test, IrBinaryOp op, IrExpr value, FactState<ValueRange> state, IrStmt branch) {
    var (type, inner) = (test.Type, test.Operand);
    if (op is not (IrBinaryOp.Less or IrBinaryOp.LessOrEqual) || !type.IsInteger || type.IsSigned || !inner.Type.IsInteger || !inner.Type.IsSigned || inner.Type.Bits != type.Bits)
      return state;

    var (local, least) = inner switch {
      IrLocalRef reference => (reference.Local, (Int128)0),
      IrBinary { Op: IrBinaryOp.Subtract, Left: IrLocalRef reference, Right: IrConst offset } => (reference.Local, offset.Value),
      IrBinary { Op: IrBinaryOp.Add, Left: IrLocalRef reference, Right: IrConst offset } => (reference.Local, -(Int128)offset.Value),
      _ => (null, (Int128)0)
    };
    var bound = this.Evaluate(value, state);
    if (local is null || bound.IsEmpty)
      return state;

    var allowed = new ValueRange(least, least + (op == IrBinaryOp.Less ? bound.Max - 1 : bound.Max));
    return !ValueRange.Of(inner.Type).Covers(allowed) ? state
      : state.With(local, RangeDomain.Instance.Meet(this.Evaluate(new IrLocalRef(local), state), allowed),
        state.Because(local).Concat(IrTree.Nodes(value).OfType<IrLocalRef>().SelectMany(other => state.Because(other.Local))).Append(branch));
  }

  private ValueRange Arithmetic(IrBinary binary, ValueRange left, ValueRange right) {
    var type = ValueRange.Of(binary.Type);
    if (left.IsEmpty || right.IsEmpty)
      return ValueRange.Unreachable;

    switch (binary.Op) {
      case IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked:
        var exact = Exact(binary.Op, left, right);
        if (IrOperators.Traps(binary.Op))
          return exact is { } kept ? RangeDomain.Instance.Meet(kept, type) : type;

        return exact is { } result && type.Covers(result) ? result : type;
      case IrBinaryOp.And when left.Min >= 0 || right.Min >= 0:
        return new ValueRange(0, left.Min >= 0 && right.Min >= 0 ? Int128.Min(left.Max, right.Max) : left.Min >= 0 ? left.Max : right.Max);
      case IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor when Bitwise(left, right) is { } bounded:
        return RangeDomain.Instance.Meet(bounded, type);
      case IrBinaryOp.Remainder when left.Min >= 0 && right.Min > 0:
        return new ValueRange(0, Int128.Min(left.Max, right.Max - 1));
      case IrBinaryOp.Divide when left.Min >= 0 && right.Min > 0:
        return new ValueRange(left.Min / right.Max, left.Max / right.Min);
      default:
        return type;
    }
  }

  /// <summary>
  /// The range <c>&amp;</c>, <c>|</c> and <c>^</c> keep (#3526): of operands in [-2^k, 2^k) - whose bits from k up are all the sign - the
  /// result is too, as each of those bits is the operation of the signs; of non-negative operands below 2^k it is non-negative and below
  /// 2^k. <see langword="null"/> where an operand exceeds 2^62 in magnitude.
  /// </summary>
  private static ValueRange? Bitwise(ValueRange left, ValueRange right) {
    for (var bits = 0; bits <= 62; ++bits) {
      var limit = (Int128)1 << bits;
      bool Within(ValueRange range) => range.Min >= -limit && range.Max < limit;
      if (!Within(left) || !Within(right))
        continue;

      return left.Min >= 0 && right.Min >= 0 ? new ValueRange(0, limit - 1) : new ValueRange(-limit, limit - 1);
    }

    return null;
  }

  /// <summary>The exact range of a sum, difference or product; <see langword="null"/> when a bound leaves <see cref="Int128"/>.</summary>
  private static ValueRange? Exact(IrBinaryOp op, ValueRange left, ValueRange right) {
    try {
      checked {
        switch (op) {
          case IrBinaryOp.Add or IrBinaryOp.AddChecked:
            return new ValueRange(left.Min + right.Min, left.Max + right.Max);
          case IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked:
            return new ValueRange(left.Min - right.Max, left.Max - right.Min);
          default:
            Int128[] corners = [left.Min * right.Min, left.Min * right.Max, left.Max * right.Min, left.Max * right.Max];
            return new ValueRange(corners.Min(), corners.Max());
        }
      }
    } catch (OverflowException) {
      return null;
    }
  }

  private static Truth Compare(IrBinaryOp op, ValueRange left, ValueRange right) {
    if (left.IsEmpty || right.IsEmpty)
      return Truth.Unknown;

    bool? holds = op switch {
      IrBinaryOp.Less => left.Max < right.Min ? true : left.Min >= right.Max ? false : null,
      IrBinaryOp.LessOrEqual => left.Max <= right.Min ? true : left.Min > right.Max ? false : null,
      IrBinaryOp.Greater => left.Min > right.Max ? true : left.Max <= right.Min ? false : null,
      IrBinaryOp.GreaterOrEqual => left.Min >= right.Max ? true : left.Max < right.Min ? false : null,
      _ => left.Min == left.Max && right.Min == right.Max && left.Min == right.Min ? true : left.Max < right.Min || right.Max < left.Min ? false : null
    };
    var truth = holds switch { true => Truth.True, false => Truth.False, _ => Truth.Unknown };
    return op != IrBinaryOp.NotEqual ? truth : truth switch { Truth.True => Truth.False, Truth.False => Truth.True, _ => Truth.Unknown };
  }

  private static bool Ordered(IrType type) => type.IsInteger || type.Representation == IrType.Bool;

  private static IrBinaryOp Negated(IrBinaryOp op) => op switch {
    IrBinaryOp.Less => IrBinaryOp.GreaterOrEqual,
    IrBinaryOp.LessOrEqual => IrBinaryOp.Greater,
    IrBinaryOp.Greater => IrBinaryOp.LessOrEqual,
    IrBinaryOp.GreaterOrEqual => IrBinaryOp.Less,
    IrBinaryOp.Equal => IrBinaryOp.NotEqual,
    _ => IrBinaryOp.Equal
  };

  private static IrBinaryOp Mirrored(IrBinaryOp op) => op switch {
    IrBinaryOp.Less => IrBinaryOp.Greater,
    IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
    IrBinaryOp.Greater => IrBinaryOp.Less,
    IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
    _ => op
  };

}
