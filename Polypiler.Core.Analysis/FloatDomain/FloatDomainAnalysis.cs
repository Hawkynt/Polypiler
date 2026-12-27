using System;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.FloatDomain;

/// <summary>
/// The classes, intervals and integrality of the floating-point variables of a function (#347), on every
/// execution reaching a point. Constants are exact; the arithmetic, the conversions and the exact
/// floating-point intrinsics pass on what <see cref="FloatTransfer"/> says, an integer converted to a float
/// the range the range analysis knows at the point; the exponentials, the hyperbolic cosine, the hypotenuse
/// and the arccosine are never negative; every other operation is <see cref="FloatFact.Unknown"/>. Branches
/// and loop heads join, loops widen. The true edge of an ordered comparison makes both operands numbers and
/// narrows a variable to the side of the other operand; its false edge narrows only operands that cannot
/// be NaN anyway. Class tests narrow the classes on both edges; they, the ordered comparisons and
/// <c>x != y</c> are decided where the facts settle them. The facts of a converted integer follow
/// PB-Compiler's <c>FpDomainAnalysis</c> (see <c>THIRD-PARTY-NOTICE.PB-Compiler.txt</c>).
/// </summary>
public sealed class FloatDomainAnalysis : TreeDataflow<FloatFact>, IFactProvider<FloatFact>, IComparisonDecider {

  private readonly RangeAnalysis _ranges;

  /// <summary>The analysis as the analysis manager (#90) computes and caches it.</summary>
  public static AnalysisKey<IFactProvider<FloatFact>> Key { get; } = new("float-domain", static (function, _) => new FloatDomainAnalysis(function));

  /// <summary>Prepares the analysis of a function; it runs on the first query.</summary>
  /// <param name="function">The function.</param>
  /// <param name="budget">The most statements the walk may visit.</param>
  public FloatDomainAnalysis(IrFunction function, long budget = Constant.ConstantAnalysis.DefaultBudget) : base(function, budget)
    => this._ranges = new RangeAnalysis(function, budget);

  /// <inheritdoc/>
  public Truth Decide(IrExpr comparison, ProgramPoint point) {
    this.Layout.Check(comparison, point);
    if (this.StateAt(point) is not { } state)
      return Truth.Unknown;

    this.Current = point;
    return this.Test(comparison, state);
  }

  private static bool IsFloat(IrType type) => type.Representation.IsFloat;

  /// <inheritdoc/>
  protected override FloatFact Evaluate(IrExpr expression, FactState<FloatFact> state)
    => IsFloat(expression.Type) ? FloatTransfer.Fit(this.Transfer(expression, state, FloatFormat.Of(expression.Type)), FloatFormat.Of(expression.Type)) : FloatFact.Unknown;

  private FloatFact Transfer(IrExpr expression, FactState<FloatFact> state, FloatFormat format) {
    switch (expression) {
      case IrConst constant:
        var value = IrOperators.Float(constant.Type, constant.Value);
        return format.IsSingle ? FloatFact.Constant((float)value) : FloatFact.Constant(value);
      case IrLocalRef reference:
        return state.Fact(reference.Local);
      case IrUnary { Op: IrUnaryOp.Negate or IrUnaryOp.NegateChecked } negation:
        return FloatTransfer.Negate(this.Evaluate(negation.Operand, state));
      case IrBinary binary when IsFloat(binary.Left.Type):
        return this.Binary(binary, state, format);
      case IrConvert conversion:
        return this.Convert(conversion, state, format);
      case IrIntrinsic intrinsic when intrinsic.Arguments.Count > 0 && IsFloat(intrinsic.Arguments[0].Type):
        return this.Intrinsic(intrinsic, state, format);
      case IrConditional choice:
        return this.Test(choice.Condition, state) switch {
          Truth.True => this.Evaluate(choice.WhenTrue, state),
          Truth.False => this.Evaluate(choice.WhenFalse, state),
          _ => FloatDomain.Instance.Join(this.Evaluate(choice.WhenTrue, state), this.Evaluate(choice.WhenFalse, state))
        };
      default:
        return FloatFact.Unknown;
    }
  }

  private FloatFact Binary(IrBinary binary, FactState<FloatFact> state, FloatFormat format) {
    var left = this.Evaluate(binary.Left, state);
    var right = this.Evaluate(binary.Right, state);
    return binary.Op switch {
      IrBinaryOp.Add => FloatTransfer.Add(left, right, format),
      IrBinaryOp.Subtract => FloatTransfer.Subtract(left, right, format),
      IrBinaryOp.Multiply when SameValue(binary.Left, binary.Right) => FloatTransfer.Square(left, format),
      IrBinaryOp.Multiply => FloatTransfer.Multiply(left, right, format),
      IrBinaryOp.Divide => FloatTransfer.Divide(left, right, format),
      IrBinaryOp.Remainder => FloatTransfer.Remainder(left, right, format),
      _ => FloatFact.Unknown
    };
  }

  /// <summary>Whether two operands read the same value: the same variable, or the same constant.</summary>
  private static bool SameValue(IrExpr left, IrExpr right) => left is IrLocalRef or IrConst && left == right;

  private FloatFact Convert(IrConvert conversion, FactState<FloatFact> state, FloatFormat format) {
    var source = conversion.Operand.Type.Representation;
    if (IsFloat(source)) {
      var operand = this.Evaluate(conversion.Operand, state);
      return FloatFormat.Of(source) == format ? operand : format.IsSingle ? FloatTransfer.Narrow(operand) : FloatTransfer.Extend(operand);
    }

    if (!source.IsInteger || source.IsBigInt)
      return FloatFact.Unknown;

    var (min, max) = (IrOperators.Minimum(source), IrOperators.Maximum(source));
    if (conversion.Operand is IrConst constant)
      min = max = IrOperators.Number(source, constant.Value);
    else if (this.Current is { } point && this._ranges.RangeAt(conversion.Operand, point) is { IsEmpty: false } range) {
      min = Int128.Max(min, range.Min);
      max = Int128.Min(max, range.Max);
    }

    return FloatTransfer.FromInteger((BigInteger)min, (BigInteger)max, format);
  }

  private FloatFact Intrinsic(IrIntrinsic intrinsic, FactState<FloatFact> state, FloatFormat format) {
    var arguments = intrinsic.Arguments;
    FloatFact Argument(int index) => this.Evaluate(arguments[index], state);
    return intrinsic.Op switch {
      IrIntrinsicOp.Abs => FloatTransfer.Abs(Argument(0)),
      IrIntrinsicOp.CopySign => FloatTransfer.CopySign(Argument(0), Argument(1)),
      IrIntrinsicOp.Sqrt => FloatTransfer.Sqrt(Argument(0), format),
      IrIntrinsicOp.FusedMultiplyAdd => FloatTransfer.FusedMultiplyAdd(Argument(0), Argument(1), Argument(2), format),
      IrIntrinsicOp.Min => FloatTransfer.MinMax(Argument(0), Argument(1), smaller: true),
      IrIntrinsicOp.Max => FloatTransfer.MinMax(Argument(0), Argument(1), smaller: false),
      IrIntrinsicOp.MinNumber or IrIntrinsicOp.MaxNumber => FloatTransfer.Either(Argument(0), Argument(1), nanOnlyFromBoth: true),
      IrIntrinsicOp.MinMagnitude or IrIntrinsicOp.MaxMagnitude => FloatTransfer.Either(Argument(0), Argument(1), nanOnlyFromBoth: false),
      IrIntrinsicOp.Floor => FloatTransfer.Round(Argument(0), Math.Floor, format),
      IrIntrinsicOp.Ceiling => FloatTransfer.Round(Argument(0), Math.Ceiling, format),
      IrIntrinsicOp.Truncate => FloatTransfer.Round(Argument(0), Math.Truncate, format),
      IrIntrinsicOp.RoundEven => FloatTransfer.Round(Argument(0), value => Math.Round(value, MidpointRounding.ToEven), format),
      IrIntrinsicOp.RoundAway => FloatTransfer.Round(Argument(0), value => Math.Round(value, MidpointRounding.AwayFromZero), format),
      IrIntrinsicOp.RoundHalfUp => FloatTransfer.Round(Argument(0), IrOperators.RoundHalfUp, format),
      IrIntrinsicOp.Exp or IrIntrinsicOp.Exp2 or IrIntrinsicOp.Exp10 => FloatTransfer.NonNegative(Argument(0)),
      IrIntrinsicOp.Hypot => FloatTransfer.NonNegative(Argument(0), Argument(1)),
      IrIntrinsicOp.Cosh => FloatDomain.Instance.Meet(FloatTransfer.NonNegative(Argument(0)), FloatFact.Of(FloatClass.NaN | FloatClass.PosNormal | FloatClass.PosInfinity, 1, null, false)),
      IrIntrinsicOp.Acos => FloatFact.Of(FloatClass.NaN | FloatClasses.SignClear & ~FloatClass.PosInfinity, 0, null, false),
      _ => FloatFact.Unknown
    };
  }

  /// <inheritdoc/>
  protected override Truth Test(IrExpr condition, FactState<FloatFact> state) {
    switch (condition) {
      case IrUnary { Op: IrUnaryOp.LogicalNot } negation:
        return Negated(this.Test(negation.Operand, state));
      case IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } logical:
        var (left, right) = (this.Test(logical.Left, state), this.Test(logical.Right, state));
        var absorbing = logical.Op == IrBinaryOp.LogicalAnd ? Truth.False : Truth.True;
        return left == absorbing || right == absorbing ? absorbing
          : left != Truth.Unknown && right != Truth.Unknown ? Negated(absorbing)
          : Truth.Unknown;
      case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison when IsFloat(comparison.Left.Type):
        return this.Compare(comparison, state);
      case IrIntrinsic { Arguments.Count: 1 } test when IsFloat(test.Arguments[0].Type) && Tested(test.Op) is { } classes:
        var fact = this.Evaluate(test.Arguments[0], state);
        if (fact.IsUnreachable || test.Op == IrIntrinsicOp.IsNegative && fact.CanBeNaN)
          return Truth.Unknown;
        if (test.Op == IrIntrinsicOp.IsInteger)
          return (fact.Classes & ~(FloatClasses.Finite & ~FloatClass.NegSubnormal & ~FloatClass.PosSubnormal)) == 0 && fact.Integral ? Truth.True
            : (fact.Classes & FloatClasses.Finite & ~FloatClass.NegSubnormal & ~FloatClass.PosSubnormal) == 0 ? Truth.False
            : Truth.Unknown;

        return (fact.Classes & ~classes) == 0 ? Truth.True : (fact.Classes & classes) == 0 ? Truth.False : Truth.Unknown;
      default:
        return Truth.Unknown;
    }
  }

  /// <summary>
  /// The classes a class test is true of; <see cref="IrIntrinsicOp.IsNegative"/> reads the sign bit, which a
  /// NaN may have or not, so it is true of no NaN for sure and false of none.
  /// </summary>
  private static FloatClass? Tested(IrIntrinsicOp op) => op switch {
    IrIntrinsicOp.IsNaN => FloatClass.NaN,
    IrIntrinsicOp.IsInfinity => FloatClasses.Infinity,
    IrIntrinsicOp.IsFinite => FloatClasses.Finite,
    IrIntrinsicOp.IsNormal => FloatClass.NegNormal | FloatClass.PosNormal,
    IrIntrinsicOp.IsSubnormal => FloatClass.NegSubnormal | FloatClass.PosSubnormal,
    IrIntrinsicOp.IsNegative => FloatClasses.SignSet,
    IrIntrinsicOp.IsInteger => FloatClasses.Finite,
    _ => null
  };

  /// <summary>
  /// An ordered comparison (<c>!=</c> is the negated equality, true of a NaN): false when either side is
  /// always a NaN or the intervals rule the relation out; true when neither side can be NaN and the
  /// intervals settle it, or for <c>x == x</c> of a variable that cannot be NaN.
  /// </summary>
  private Truth Compare(IrBinary comparison, FactState<FloatFact> state) {
    if (comparison.Op == IrBinaryOp.NotEqual)
      return Negated(this.Compare(comparison with { Op = IrBinaryOp.Equal }, state));

    var left = this.Evaluate(comparison.Left, state);
    var right = this.Evaluate(comparison.Right, state);
    if (left.IsUnreachable || right.IsUnreachable)
      return Truth.Unknown;
    if (!left.HasNumbers || !right.HasNumbers)
      return Truth.False;

    var nanFree = !left.CanBeNaN && !right.CanBeNaN;
    if (comparison.Op == IrBinaryOp.Equal && SameValue(comparison.Left, comparison.Right))
      return nanFree ? Truth.True : Truth.Unknown;

    var (holds, fails) = comparison.Op switch {
      IrBinaryOp.Equal => (left.Low == left.High && right.Low == right.High && left.Low == right.Low, left.High < right.Low || right.High < left.Low),
      IrBinaryOp.Less => (left.High < right.Low, left.Low >= right.High),
      IrBinaryOp.LessOrEqual => (left.High <= right.Low, left.Low > right.High),
      IrBinaryOp.Greater => (left.Low > right.High, left.High <= right.Low),
      _ => (left.Low >= right.High, left.High < right.Low)
    };
    return fails ? Truth.False : holds && nanFree ? Truth.True : Truth.Unknown;
  }

  private static Truth Negated(Truth truth) => truth switch { Truth.True => Truth.False, Truth.False => Truth.True, _ => Truth.Unknown };

  /// <inheritdoc/>
  protected override FactState<FloatFact> Refine(IrExpr condition, bool outcome, FactState<FloatFact> state, IrStmt branch) {
    switch (condition) {
      case IrUnary { Op: IrUnaryOp.LogicalNot } negation:
        return this.Refine(negation.Operand, !outcome, state, branch);
      case IrBinary { Op: IrBinaryOp.LogicalAnd } conjunction when outcome:
        return this.Refine(conjunction.Right, true, this.Refine(conjunction.Left, true, state, branch), branch);
      case IrBinary { Op: IrBinaryOp.LogicalOr } disjunction when !outcome:
        return this.Refine(disjunction.Right, false, this.Refine(disjunction.Left, false, state, branch), branch);
      case IrBinary { Op: IrBinaryOp.NotEqual } inequality when IsFloat(inequality.Left.Type):
        return this.Refine(inequality with { Op = IrBinaryOp.Equal }, !outcome, state, branch);
      case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison when IsFloat(comparison.Left.Type):
        return this.Ordered(comparison, outcome, state, branch);
      case IrIntrinsic { Arguments: [IrLocalRef reference] } test when IsFloat(reference.Type) && Tested(test.Op) is { } classes:
        var known = state.Fact(reference.Local);
        var narrowed = test.Op switch {
          IrIntrinsicOp.IsNegative => FloatFact.Of(known.Classes & ((outcome ? FloatClasses.SignSet : FloatClasses.SignClear) | FloatClass.NaN), known.Min, known.Max, known.Integral),
          IrIntrinsicOp.IsInteger when outcome => FloatFact.Of(known.Classes & classes, known.Min, known.Max, true),
          IrIntrinsicOp.IsInteger => known,
          _ => FloatFact.Of(known.Classes & (outcome ? classes : ~classes), known.Min, known.Max, known.Integral)
        };
        return narrowed == known ? state : state.With(reference.Local, narrowed, state.Because(reference.Local).Append(branch));
      default:
        return state;
    }
  }

  /// <summary>
  /// The edge of an ordered comparison: where it holds both operands are numbers in relation; where it fails,
  /// operands that are numbers anyway are in the negated relation, and nothing is learnt otherwise.
  /// </summary>
  private FactState<FloatFact> Ordered(IrBinary comparison, bool outcome, FactState<FloatFact> state, IrStmt branch) {
    var op = comparison.Op;
    if (!outcome) {
      if (this.Evaluate(comparison.Left, state).CanBeNaN || this.Evaluate(comparison.Right, state).CanBeNaN || op == IrBinaryOp.Equal)
        return state;

      op = op switch {
        IrBinaryOp.Less => IrBinaryOp.GreaterOrEqual,
        IrBinaryOp.LessOrEqual => IrBinaryOp.Greater,
        IrBinaryOp.Greater => IrBinaryOp.LessOrEqual,
        _ => IrBinaryOp.Less
      };
    }

    state = this.Learn(comparison.Left, op, comparison.Right, state, branch);
    return this.Learn(comparison.Right, Mirrored(op), comparison.Left, state, branch);
  }

  private static IrBinaryOp Mirrored(IrBinaryOp op) => op switch {
    IrBinaryOp.Less => IrBinaryOp.Greater,
    IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
    IrBinaryOp.Greater => IrBinaryOp.Less,
    IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
    _ => op
  };

  /// <summary>Narrows a variable <c>x</c> on an edge where <c>x op other</c> holds: a number, inside what the bounds of the other side allow.</summary>
  private FactState<FloatFact> Learn(IrExpr side, IrBinaryOp op, IrExpr other, FactState<FloatFact> state, IrStmt branch) {
    if (side is not IrLocalRef reference)
      return state;

    var format = FloatFormat.Of(reference.Type);
    var bound = this.Evaluate(other, state);
    var known = state.Fact(reference.Local);
    var numbers = FloatFact.Of(FloatClasses.Numbers, null, null, false);
    var allowed = !bound.HasNumbers ? FloatFact.Unreachable : op switch {
      IrBinaryOp.Equal => FloatFact.Of(FloatClasses.Numbers, bound.Min, bound.Max, bound.Integral),
      IrBinaryOp.Less => FloatFact.Of(FloatClasses.Numbers, null, bound.Max is { } high ? format.Previous(high) : null, false),
      IrBinaryOp.LessOrEqual => FloatFact.Of(FloatClasses.Numbers, null, bound.Max, false),
      IrBinaryOp.Greater => FloatFact.Of(FloatClasses.Numbers, bound.Min is { } low ? format.Next(low) : null, null, false),
      _ => FloatFact.Of(FloatClasses.Numbers, bound.Min, null, false)
    };
    if (op == IrBinaryOp.Equal && bound.Classes == FloatClass.PosInfinity || op == IrBinaryOp.Equal && bound.Classes == FloatClass.NegInfinity)
      allowed = FloatFact.Of(bound.Classes, null, null, false);

    var narrowed = FloatTransfer.Fit(FloatDomain.Instance.Meet(known, FloatDomain.Instance.Meet(numbers, allowed)), format);
    return narrowed == known ? state : state.With(reference.Local, narrowed, state.Because(reference.Local).Append(branch));
  }

}

/// <summary>The floating-point domain on the fact facade.</summary>
public static class FloatFacts {

  /// <summary>The float fact of a value at a point: <see cref="ValueFacts.Get{TFact}(IrExpr, ProgramPoint)"/> of <see cref="FloatFact"/>.</summary>
  /// <param name="facts">The facade.</param>
  /// <param name="value">The value.</param>
  /// <param name="point">The point.</param>
  /// <returns>The fact; Unknown when no float-domain analysis is registered.</returns>
  public static FloatFact FloatAt(this ValueFacts facts, IrExpr value, ProgramPoint point) {
    ArgumentNullException.ThrowIfNull(facts);
    return facts.Get<FloatFact>(value, point);
  }

}
