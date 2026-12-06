using System;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.KnownBits;

/// <summary>
/// The known bits of the integer and truth variables of a function (#89): which bits are 0 and which are 1
/// on every execution reaching a point. Constants know every bit; the bitwise operations, sums,
/// differences, products, shifts, width changes, rotations, bit and byte reversals and bit counts pass on
/// what <see cref="KnownBitsTransfer"/> says; where branches meet only the bits both sides agree on stay.
/// The edge of <c>v == c</c> learns <c>c</c>'s bits for <c>v</c>, the edge of <c>(v &amp; m) == c</c> the
/// bits under <c>m</c>; an equality a known bit contradicts and an unsigned ordering the extreme values
/// settle are decided.
/// </summary>
public sealed class KnownBitsAnalysis : TreeDataflow<KnownBits>, IFactProvider<KnownBits>, IComparisonDecider {

  /// <summary>The analysis as the analysis manager (#90) computes and caches it.</summary>
  public static AnalysisKey<IFactProvider<KnownBits>> Key { get; } = new("known-bits", static (function, _) => new KnownBitsAnalysis(function));

  /// <summary>Prepares the analysis of a function; it runs on the first query.</summary>
  /// <param name="function">The function.</param>
  /// <param name="budget">The most statements the walk may visit.</param>
  public KnownBitsAnalysis(IrFunction function, long budget = Constant.ConstantAnalysis.DefaultBudget) : base(function, budget) { }

  /// <inheritdoc/>
  public Truth Decide(IrExpr comparison, ProgramPoint point) {
    this.Layout.Check(comparison, point);
    return this.StateAt(point) is { } state ? this.Test(comparison, state) : Truth.Unknown;
  }

  /// <summary>The number of bits of the values of a type the domain speaks of; 0 for any other type.</summary>
  /// <param name="type">The type.</param>
  /// <returns>The width: the bits of an integer, 1 for a truth value.</returns>
  public static int WidthOf(IrType type) {
    ArgumentNullException.ThrowIfNull(type);
    return type.IsInteger ? type.Bits : type.Representation == IrType.Bool ? 1 : 0;
  }

  /// <inheritdoc/>
  protected override KnownBits Evaluate(IrExpr expression, FactState<KnownBits> state) {
    var width = WidthOf(expression.Type);
    if (width == 0)
      return KnownBits.Unknown;

    var fact = this.Transfer(expression, state, width);
    return fact.Width == width && !fact.IsUnknown ? fact : KnownBits.None(width);
  }

  private KnownBits Transfer(IrExpr expression, FactState<KnownBits> state, int width) {
    switch (expression) {
      case IrConst constant:
        return KnownBits.Constant(width, constant.Value);
      case IrLocalRef reference:
        return state.Fact(reference.Local);
      case IrBinary { Op: >= IrBinaryOp.Equal } or IrUnary { Op: IrUnaryOp.LogicalNot }:
        return this.Test(expression, state) switch {
          Truth.True => KnownBits.Constant(1, 1),
          Truth.False => KnownBits.Constant(1, 0),
          _ => KnownBits.None(1)
        };
      case IrBinary binary when binary.Left.Type == binary.Type:
        return this.Binary(binary, state, width);
      case IrUnary unary:
        return this.Unary(unary, state);
      case IrConvert conversion when WidthOf(conversion.Operand.Type) > 0:
        return Convert(this.Evaluate(conversion.Operand, state), conversion.Operand.Type, width);
      case IrConditional choice:
        return this.Test(choice.Condition, state) switch {
          Truth.True => this.Evaluate(choice.WhenTrue, state),
          Truth.False => this.Evaluate(choice.WhenFalse, state),
          _ => KnownBitsDomain.Instance.Join(this.Evaluate(choice.WhenTrue, state), this.Evaluate(choice.WhenFalse, state))
        };
      case IrIntrinsic intrinsic when intrinsic.Arguments.Count > 0 && WidthOf(intrinsic.Arguments[0].Type) is > 0 and var of:
        return this.Intrinsic(intrinsic, state, of, width);
      default:
        return KnownBits.None(width);
    }
  }

  private KnownBits Binary(IrBinary binary, FactState<KnownBits> state, int width) {
    var left = this.Evaluate(binary.Left, state);
    var right = this.Evaluate(binary.Right, state);
    switch (binary.Op) {
      case IrBinaryOp.And:
        return KnownBitsTransfer.And(left, right);
      case IrBinaryOp.Or:
        return KnownBitsTransfer.Or(left, right);
      case IrBinaryOp.Xor:
        return KnownBitsTransfer.Xor(left, right);
      // A checked operation that does not trap has the value the wrapping one has.
      case IrBinaryOp.Add or IrBinaryOp.AddChecked:
        return KnownBitsTransfer.Add(left, right);
      case IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked:
        return KnownBitsTransfer.Subtract(left, right);
      case IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked:
        return KnownBitsTransfer.Multiply(left, right);
      case IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical:
        return Shift(binary.Op == IrBinaryOp.ShiftRight && binary.Type.IsSigned ? IrBinaryOp.ShiftRight
          : binary.Op == IrBinaryOp.ShiftLeft ? IrBinaryOp.ShiftLeft : IrBinaryOp.ShiftRightLogical, left, right, width);
      case IrBinaryOp.Divide or IrBinaryOp.Remainder when left.IsConstant && right.IsConstant:
        return Fold(binary, [left, right], width);
      default:
        return KnownBits.None(width);
    }
  }

  /// <summary>A shift by an <c>i32</c> count, of which the low bits below the width count; by an unknown count only what every count keeps.</summary>
  private static KnownBits Shift(IrBinaryOp op, KnownBits value, KnownBits count, int width) {
    if (count.IsConstant) {
      var amount = (int)(count.Ones & (width - 1));
      return op switch {
        IrBinaryOp.ShiftLeft => KnownBitsTransfer.ShiftLeft(value, amount),
        IrBinaryOp.ShiftRight => KnownBitsTransfer.ShiftRightArithmetic(value, amount),
        _ => KnownBitsTransfer.ShiftRightLogical(value, amount)
      };
    }

    return op switch {
      IrBinaryOp.ShiftLeft => KnownBitsTransfer.ShiftLeftByAny(value),
      IrBinaryOp.ShiftRight => KnownBitsTransfer.ShiftRightArithmeticByAny(value),
      _ => KnownBitsTransfer.ShiftRightLogicalByAny(value)
    };
  }

  private KnownBits Unary(IrUnary unary, FactState<KnownBits> state) {
    var operand = this.Evaluate(unary.Operand, state);
    // LogicalNot is a condition; what is left is a complement or a negation, checked or not.
    return unary.Op == IrUnaryOp.BitNot ? KnownBitsTransfer.Not(operand) : KnownBitsTransfer.Negate(operand);
  }

  /// <summary>A conversion between integers - or from a truth value - is a truncation, an extension by the source's signedness, or the same bits.</summary>
  private static KnownBits Convert(KnownBits operand, IrType from, int width) {
    var source = WidthOf(from);
    return width < source ? KnownBitsTransfer.Truncate(operand, width)
      : width == source ? operand with { Width = width }
      : from.IsSigned ? KnownBitsTransfer.SignExtend(operand, width) : KnownBitsTransfer.ZeroExtend(operand, width);
  }

  private KnownBits Intrinsic(IrIntrinsic intrinsic, FactState<KnownBits> state, int of, int width) {
    var value = this.Evaluate(intrinsic.Arguments[0], state);
    switch (intrinsic.Op) {
      case IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight when intrinsic.Arguments.Count == 2 && this.Evaluate(intrinsic.Arguments[1], state) is { IsConstant: true } count:
        // The count is an i32 taken modulo the width, a negative one included.
        var amount = (int)(((long)(int)(uint)count.Ones % of + of) % of);
        return KnownBitsTransfer.RotateLeft(value, intrinsic.Op == IrIntrinsicOp.RotateLeft ? amount : (of - amount) % of);
      case IrIntrinsicOp.BitReverse:
        return KnownBitsTransfer.ReverseBits(value);
      case IrIntrinsicOp.ByteSwap:
        return KnownBitsTransfer.ReverseBytes(value);
      case IrIntrinsicOp.PopCount or IrIntrinsicOp.LeadingZeroCount or IrIntrinsicOp.TrailingZeroCount when value.IsConstant:
        return Fold(intrinsic, [value], width);
      case IrIntrinsicOp.PopCount or IrIntrinsicOp.LeadingZeroCount or IrIntrinsicOp.TrailingZeroCount:
        return KnownBitsTransfer.Count(of, width);
      case IrIntrinsicOp.Parity:
        return KnownBitsTransfer.Count(1, width);
      default:
        return KnownBits.None(width);
    }
  }

  /// <inheritdoc/>
  protected override Truth Test(IrExpr condition, FactState<KnownBits> state) {
    switch (condition) {
      case IrUnary { Op: IrUnaryOp.LogicalNot } negation:
        return Negated(this.Test(negation.Operand, state));
      case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } logical:
        var (left, right) = (this.Test(logical.Left, state), this.Test(logical.Right, state));
        var absorbing = logical.Op == IrBinaryOp.LogicalAnd ? Truth.False : Truth.True;
        return left == absorbing || right == absorbing ? absorbing
          : left != Truth.Unknown && right != Truth.Unknown ? Negated(absorbing)
          : Truth.Unknown;
      case IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual } equality when WidthOf(equality.Left.Type) > 0:
        var equal = Equal(this.Evaluate(equality.Left, state), this.Evaluate(equality.Right, state));
        return equality.Op == IrBinaryOp.Equal ? equal : Negated(equal);
      case IrBinary { Op: >= IrBinaryOp.Less and <= IrBinaryOp.GreaterOrEqual } ordering when WidthOf(ordering.Left.Type) > 0 && !ordering.Left.Type.IsSigned:
        return Order(ordering.Op, this.Evaluate(ordering.Left, state), this.Evaluate(ordering.Right, state));
      case IrBinary { Op: >= IrBinaryOp.Equal }:
        // Signed orderings and floating-point comparisons are not read from bits here.
        return Truth.Unknown;
      default:
        var fact = this.Evaluate(condition, state);
        return condition.Type.Representation != IrType.Bool || !fact.IsConstant ? Truth.Unknown : fact.Ones.IsZero ? Truth.False : Truth.True;
    }
  }

  /// <summary>Two values are unequal when a bit is known 1 in one and 0 in the other, and equal when both are the same constant.</summary>
  private static Truth Equal(KnownBits left, KnownBits right) {
    if (!((left.Ones & right.Zeros) | (left.Zeros & right.Ones)).IsZero)
      return Truth.False;

    return left.IsConstant && right.IsConstant ? Truth.True : Truth.Unknown;
  }

  /// <summary>An unsigned ordering the smallest and largest values the bits allow decide.</summary>
  private static Truth Order(IrBinaryOp op, KnownBits left, KnownBits right) {
    bool? holds = op switch {
      IrBinaryOp.Less => left.MaxValue < right.MinValue ? true : left.MinValue >= right.MaxValue ? false : null,
      IrBinaryOp.LessOrEqual => left.MaxValue <= right.MinValue ? true : left.MinValue > right.MaxValue ? false : null,
      IrBinaryOp.Greater => left.MinValue > right.MaxValue ? true : left.MaxValue <= right.MinValue ? false : null,
      _ => left.MinValue >= right.MaxValue ? true : left.MaxValue < right.MinValue ? false : null
    };
    return holds switch { true => Truth.True, false => Truth.False, _ => Truth.Unknown };
  }

  private static Truth Negated(Truth truth) => truth switch { Truth.True => Truth.False, Truth.False => Truth.True, _ => Truth.Unknown };

  /// <inheritdoc/>
  protected override FactState<KnownBits> Refine(IrExpr condition, bool outcome, FactState<KnownBits> state, IrStmt branch) {
    switch (condition) {
      case IrLocalRef reference when reference.Type.Representation == IrType.Bool:
        return state.With(reference.Local, KnownBitsDomain.Instance.Meet(state.Fact(reference.Local), KnownBits.Constant(1, outcome ? 1 : 0)), state.Because(reference.Local).Append(branch));
      case IrUnary { Op: IrUnaryOp.LogicalNot } negation:
        return this.Refine(negation.Operand, !outcome, state, branch);
      case IrBinary { Op: IrBinaryOp.LogicalAnd } conjunction when outcome:
        return this.Refine(conjunction.Right, true, this.Refine(conjunction.Left, true, state, branch), branch);
      case IrBinary { Op: IrBinaryOp.LogicalOr } disjunction when !outcome:
        return this.Refine(disjunction.Right, false, this.Refine(disjunction.Left, false, state, branch), branch);
      case IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual } equality when outcome == (equality.Op == IrBinaryOp.Equal) && WidthOf(equality.Left.Type) > 0:
        return this.Learn(equality.Right, equality.Left, this.Learn(equality.Left, equality.Right, state, branch), branch);
      default:
        return state;
    }
  }

  /// <summary>
  /// The state where <paramref name="side"/> equals <paramref name="other"/>: a variable gets the other
  /// side's bits; a variable masked by a value gets them under the bits known 1 in the mask.
  /// </summary>
  private FactState<KnownBits> Learn(IrExpr side, IrExpr other, FactState<KnownBits> state, IrStmt branch) {
    var value = this.Evaluate(other, state);
    var (local, learned) = side switch {
      IrLocalRef reference => (reference, value),
      IrBinary { Op: IrBinaryOp.And, Left: IrLocalRef reference } masked => (reference, Under(value, this.Evaluate(masked.Right, state))),
      IrBinary { Op: IrBinaryOp.And, Right: IrLocalRef reference } masked => (reference, Under(value, this.Evaluate(masked.Left, state))),
      _ => (null, KnownBits.Unknown)
    };
    if (local is null || learned.IsUnknown)
      return state;

    var because = state.Because(local.Local).Concat(IrTree.Nodes(side).Concat(IrTree.Nodes(other)).OfType<IrLocalRef>().SelectMany(read => state.Because(read.Local))).Append(branch);
    return state.With(local.Local, KnownBitsDomain.Instance.Meet(this.Evaluate(local, state), learned), because);
  }

  /// <summary>The bits of a value under the bits known 1 in a mask.</summary>
  private static KnownBits Under(KnownBits value, KnownBits mask) => new(value.Width, value.Zeros & mask.Ones, value.Ones & mask.Ones);

  /// <summary>An operation whose operands are all known, with those values, as the interpreter computes it; no bit known when it traps.</summary>
  private static KnownBits Fold(IrExpr operation, KnownBits[] operands, int width) {
    var constants = IrTree.Operands(operation).Select((operand, index) => (IrExpr)new IrConst(operand.Type, Signed(operands[index], operand.Type))).ToList();
    var function = new IrFunction("value", true, operation.Type, [], [], new IrBlock([new IrReturn(IrTree.With(operation, constants))]));
    try {
      return KnownBits.Constant(width, IrInterpreter.Call(new IrModule("known-bits", [function]), function.Name, []) switch {
        ulong word => word,
        var number => System.Convert.ToInt64(number, System.Globalization.CultureInfo.InvariantCulture)
      });
    } catch (IrException) {
      return KnownBits.None(width);
    }
  }

  /// <summary>The value of a constant fact as <see cref="IrConst.Value"/> holds it: signed for a signed type, the bits of a <c>u64</c> otherwise.</summary>
  private static long Signed(KnownBits fact, IrType type) {
    var value = fact.Ones;
    if (type.IsSigned && value >= BigInteger.One << (fact.Width - 1))
      value -= BigInteger.One << fact.Width;

    return value > long.MaxValue ? unchecked((long)(ulong)value) : (long)value;
  }

}

/// <summary>The known-bits domain on the fact facade.</summary>
public static class KnownBitsFacts {

  /// <summary>The known bits of a value at a point: <see cref="ValueFacts.Get{TFact}(IrExpr, ProgramPoint)"/> of <see cref="KnownBits"/>.</summary>
  /// <param name="facts">The facade.</param>
  /// <param name="value">The value.</param>
  /// <param name="point">The point.</param>
  /// <returns>The fact; Unknown when no known-bits analysis is registered.</returns>
  public static KnownBits KnownBitsAt(this ValueFacts facts, IrExpr value, ProgramPoint point) {
    ArgumentNullException.ThrowIfNull(facts);
    return facts.Get<KnownBits>(value, point);
  }

}
