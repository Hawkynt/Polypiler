using System;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Congruence;

/// <summary>
/// The congruences of the integer variables of a function (#84): <c>v ≡ r (mod m)</c>, the value read as
/// unsigned, on every execution reaching a point. Constants are exact; sums, differences, products, shifts
/// left by a constant, masks with a constant, unsigned remainders by a constant and width changes pass on
/// what <see cref="CongruenceTransfer"/> says. An operation the range analysis does not prove free of
/// wrapping in the unsigned view keeps only the power-of-two part of its modulus. Branches and loop heads
/// join. The edges of <c>v % c == k</c> (unsigned) and <c>(v &amp; (2^j − 1)) == k</c> meet <c>v</c> with
/// <c>(c, k)</c> and <c>(2^j, k)</c>; an equality whose residues disagree is decided False.
/// </summary>
public sealed class CongruenceAnalysis : TreeDataflow<Congruence>, IFactProvider<Congruence>, IComparisonDecider {

  private readonly RangeAnalysis _ranges;

  /// <summary>The analysis as the analysis manager (#90) computes and caches it.</summary>
  public static AnalysisKey<IFactProvider<Congruence>> Key { get; } = new("congruence", static (function, _) => new CongruenceAnalysis(function));

  /// <summary>Prepares the analysis of a function; it runs on the first query.</summary>
  /// <param name="function">The function.</param>
  /// <param name="budget">The most statements the walk may visit.</param>
  public CongruenceAnalysis(IrFunction function, long budget = Constant.ConstantAnalysis.DefaultBudget) : base(function, budget)
    => this._ranges = new RangeAnalysis(function, budget);

  /// <inheritdoc/>
  public Truth Decide(IrExpr comparison, ProgramPoint point) {
    this.Layout.Check(comparison, point);
    if (this.StateAt(point) is not { } state)
      return Truth.Unknown;

    this.Current = point;
    return this.Test(comparison, state);
  }

  /// <summary>The number of bits of the values of a type the domain speaks of: those of an integer, 0 for any other type.</summary>
  /// <param name="type">The type.</param>
  /// <returns>The width.</returns>
  public static int WidthOf(IrType type) {
    ArgumentNullException.ThrowIfNull(type);
    return type.IsInteger ? type.Bits : 0;
  }

  /// <inheritdoc/>
  protected override Congruence Evaluate(IrExpr expression, FactState<Congruence> state) {
    var width = WidthOf(expression.Type);
    return width == 0 ? Congruence.Unknown : this.Transfer(expression, state, width);
  }

  private Congruence Transfer(IrExpr expression, FactState<Congruence> state, int width) {
    switch (expression) {
      case IrConst constant:
        return CongruenceTransfer.Constant(width, constant.Value);
      case IrLocalRef reference:
        return state.Fact(reference.Local);
      case IrBinary binary when binary.Left.Type == binary.Type:
        return this.Binary(binary, state, width);
      case IrConvert conversion when WidthOf(conversion.Operand.Type) is > 0 and var source:
        return this.Convert(conversion, this.Evaluate(conversion.Operand, state), source, width);
      case IrConditional choice:
        return this.Test(choice.Condition, state) switch {
          Truth.True => this.Evaluate(choice.WhenTrue, state),
          Truth.False => this.Evaluate(choice.WhenFalse, state),
          _ => CongruenceDomain.Instance.Join(this.Evaluate(choice.WhenTrue, state), this.Evaluate(choice.WhenFalse, state))
        };
      default:
        return Congruence.Unknown;
    }
  }

  private Congruence Binary(IrBinary binary, FactState<Congruence> state, int width) {
    var left = this.Evaluate(binary.Left, state);
    var right = this.Evaluate(binary.Right, state);
    switch (binary.Op) {
      case IrBinaryOp.Add or IrBinaryOp.AddChecked:
        return this.Fit(binary, CongruenceTransfer.Add(left, right), width, (a, b) => a.Max + b.Max, null);
      case IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked:
        return this.Fit(binary, CongruenceTransfer.Subtract(left, right), width, null, (a, b) => a.Min >= b.Max);
      case IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked:
        return this.Fit(binary, CongruenceTransfer.Multiply(left, right), width, (a, b) => a.Max * b.Max, null);
      case IrBinaryOp.ShiftLeft when binary.Right is IrConst count:
        // The count is the low bits of an i32, as the IR masks it.
        var amount = (int)(count.Value & (width - 1));
        return this.Fit(binary, CongruenceTransfer.ShiftLeft(left, amount), width, (a, _) => a.Max << amount, null);
      case IrBinaryOp.And when binary.Right is IrConst mask:
        return CongruenceDomain.Instance.Meet(CongruenceTransfer.AndConstant(width, mask.Value), Unreached(left));
      case IrBinaryOp.And when binary.Left is IrConst mask:
        return CongruenceDomain.Instance.Meet(CongruenceTransfer.AndConstant(width, mask.Value), Unreached(right));
      case IrBinaryOp.Remainder when !binary.Type.IsSigned && right.IsConstant && !right.Residue.IsZero:
        return CongruenceTransfer.UnsignedRemainder(left, right.Residue);
      default:
        return Congruence.Unknown;
    }
  }

  /// <summary>Unreachable stays unreachable through an operation; anything else is no constraint.</summary>
  private static Congruence Unreached(Congruence operand) => operand.IsUnreachable ? Congruence.Unreachable : Congruence.Unknown;

  /// <summary>
  /// The fact of an operation's result: the mathematical result where the operation cannot wrap in the
  /// unsigned view - a checked unsigned operation that does not trap, or one whose operand ranges keep it
  /// inside the type - and otherwise the result reduced modulo <c>2^width</c>.
  /// </summary>
  private Congruence Fit(IrBinary binary, Congruence fact, int width, Func<(BigInteger Min, BigInteger Max), (BigInteger Min, BigInteger Max), BigInteger>? largest, Func<(BigInteger Min, BigInteger Max), (BigInteger Min, BigInteger Max), bool>? fits) {
    var checkedUnsigned = IrOperators.Traps(binary.Op) && !binary.Type.IsSigned;
    var cannotWrap = checkedUnsigned || (this.Unsigned(binary.Left, width) is { } left && this.Unsigned(binary.Right, width) is { } right
      && (largest is null || largest(left, right) < BigInteger.One << width) && (fits is null || fits(left, right)));
    return cannotWrap && (fact.IsConstant ? fact.Residue.Sign >= 0 && fact.Residue < BigInteger.One << width : !(fact.Modulus % (BigInteger.One << width)).IsZero)
      ? fact
      : CongruenceTransfer.Wrap(fact, width);
  }

  /// <summary>The range of an operand in the unsigned view at the point being evaluated; <see langword="null"/> where it is not known to be non-negative.</summary>
  private (BigInteger Min, BigInteger Max)? Unsigned(IrExpr operand, int width) {
    if (operand is IrConst constant)
      return (constant.Value & ((BigInteger.One << width) - 1), constant.Value & ((BigInteger.One << width) - 1));

    if (this.Current is not { } point)
      return null;

    var range = this._ranges.RangeAt(operand, point);
    return range.IsEmpty || range.Min < 0 || range.Max > IrOperators.Maximum(IrType.U64) ? null : ((BigInteger)range.Min, (BigInteger)range.Max);
  }

  /// <summary>A conversion between integers: a truncation keeps the power-of-two part up to the new width, a sign extension of a possibly negative value the part up to the old one.</summary>
  private Congruence Convert(IrConvert conversion, Congruence operand, int source, int width) {
    if (width < source)
      return CongruenceTransfer.Wrap(operand, width);

    if (width == source || !conversion.Operand.Type.IsSigned)
      return operand;

    if (operand.IsConstant)
      return CongruenceTransfer.Constant(width, operand.Residue >= BigInteger.One << (source - 1) ? operand.Residue - (BigInteger.One << source) : operand.Residue);

    return this.Unsigned(conversion.Operand, source) is { } range && range.Max < BigInteger.One << (source - 1) ? operand : CongruenceTransfer.Wrap(operand, source);
  }

  /// <inheritdoc/>
  protected override Truth Test(IrExpr condition, FactState<Congruence> state) {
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
      default:
        return Truth.Unknown;
    }
  }

  /// <summary>Two values are unequal when their residues modulo the gcd of their moduli differ, and equal when both are the same constant.</summary>
  private static Truth Equal(Congruence left, Congruence right) {
    if (left.IsUnreachable || right.IsUnreachable)
      return Truth.Unknown;

    if (left.IsConstant && right.IsConstant)
      return left.Residue == right.Residue ? Truth.True : Truth.False;

    var modulus = BigInteger.GreatestCommonDivisor(left.Modulus, right.Modulus);
    return Congruence.Of(modulus, left.Residue).Residue != Congruence.Of(modulus, right.Residue).Residue ? Truth.False : Truth.Unknown;
  }

  private static Truth Negated(Truth truth) => truth switch { Truth.True => Truth.False, Truth.False => Truth.True, _ => Truth.Unknown };

  /// <inheritdoc/>
  protected override FactState<Congruence> Refine(IrExpr condition, bool outcome, FactState<Congruence> state, IrStmt branch) {
    switch (condition) {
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
  /// The state where <paramref name="side"/> equals the constant <paramref name="other"/>: <c>v % c</c>
  /// (unsigned, <c>c</c> a positive constant) gives <c>v ≡ k (mod c)</c>, <c>v &amp; (2^j − 1)</c> gives
  /// <c>v ≡ k (mod 2^j)</c>; a <c>k</c> no such value can equal makes the edge unreachable for <c>v</c>.
  /// </summary>
  private FactState<Congruence> Learn(IrExpr side, IrExpr other, FactState<Congruence> state, IrStmt branch) {
    if (other is not IrConst value)
      return state;

    var width = WidthOf(side.Type);
    var k = value.Value & ((BigInteger.One << width) - 1);
    var (local, modulus) = side switch {
      IrBinary { Op: IrBinaryOp.Remainder, Left: IrLocalRef reference, Right: IrConst divisor } when !side.Type.IsSigned && divisor.Value > 0 => (reference, new BigInteger(divisor.Value)),
      IrBinary { Op: IrBinaryOp.And, Left: IrLocalRef reference, Right: IrConst mask } when LowMask(mask.Value, width) is { } bits => (reference, bits),
      IrBinary { Op: IrBinaryOp.And, Left: IrConst mask, Right: IrLocalRef reference } when LowMask(mask.Value, width) is { } bits => (reference, bits),
      _ => (null, BigInteger.Zero)
    };
    if (local is null)
      return state;

    var learned = k < modulus ? Congruence.Of(modulus, k) : Congruence.Unreachable;
    var because = state.Because(local.Local).Append(branch);
    return state.With(local.Local, CongruenceDomain.Instance.Meet(state.Fact(local.Local), learned), because);
  }

  /// <summary><c>2^j</c> for a mask <c>2^j − 1</c> within the width, <c>j ≥ 1</c>; <see langword="null"/> for any other mask.</summary>
  private static BigInteger? LowMask(long mask, int width) {
    var bits = (new BigInteger(mask) & ((BigInteger.One << width) - 1)) + 1;
    return bits > 1 && bits.IsPowerOfTwo ? bits : null;
  }

}

/// <summary>The congruence domain on the fact facade.</summary>
public static class CongruenceFacts {

  /// <summary>The congruence of a value at a point: <see cref="ValueFacts.Get{TFact}(IrExpr, ProgramPoint)"/> of <see cref="Congruence"/>.</summary>
  /// <param name="facts">The facade.</param>
  /// <param name="value">The value.</param>
  /// <param name="point">The point.</param>
  /// <returns>The fact; Unknown when no congruence analysis is registered.</returns>
  public static Congruence CongruenceAt(this ValueFacts facts, IrExpr value, ProgramPoint point) {
    ArgumentNullException.ThrowIfNull(facts);
    return facts.Get<Congruence>(value, point);
  }

}
