using System;
using System.Globalization;
using Polypiler.Core.IR;

namespace Polypiler.Core.Recognize.Rules;

/// <summary>
/// Compares an integer with an integer where its source compares a floating-point number computed from it with a
/// constant: <c>i * 0.1 &lt; 5</c> is <c>i &lt; 50</c> (#4613). Every operation between the integer and the comparison is
/// monotone, so the comparison changes its value at most once over the range of the integer; the place is searched with
/// the operations themselves, in their own formats and roundings, and never solved for.
/// </summary>
public sealed class O0613FloatThreshold : ExpressionRule {

  /// <summary>Creates the rule.</summary>
  public O0613FloatThreshold() : base("O0613", "floating-point threshold as an integer") { }

  /// <summary>What stands between an integer and a comparison.</summary>
  /// <param name="Integer">The integer.</param>
  /// <param name="Rounds">Whether anything but an exact conversion is computed.</param>
  private readonly record struct Chain(IrExpr Integer, bool Rounds);

  /// <summary>The integers a half of the comparison holds for; empty where <see cref="First"/> is above <see cref="Last"/>.</summary>
  private readonly record struct Span(Int128 First, Int128 Last) {

    public bool IsEmpty => this.First > this.Last;

    public Span Meet(Span other) => new(Int128.Max(this.First, other.First), Int128.Min(this.Last, other.Last));

  }

  /// <inheritdoc/>
  protected override IrExpr? Recognize(IrExpr expression, RuleContext context) {
    if (context.Target.FloatThresholdBits == 0 || expression is not IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } comparison || !comparison.Left.Type.IsFloat)
      return null;

    var (image, op, threshold) = (comparison.Left, comparison.Op, comparison.Right);
    if (image is IrConst)
      (image, op, threshold) = (threshold, Mirrored(op), image);

    if (threshold is not IrConst constant || image is IrConst || double.IsNaN(Number(constant)))
      return null;

    if (Follow(image) is not { } chain) {
      if (Converts(image))
        context.Refuse(this.Id, RefusalReason.Shape, "the operations on the integer are not each monotone: conversions, and sums, products and quotients with a constant");

      return null;
    }

    var (integer, type) = (chain.Integer, chain.Integer.Type);
    if (!chain.Rounds) {
      context.Refuse(this.Id, RefusalReason.Profitability, "an exact conversion alone costs nothing");
      return null;
    }

    if (type.Bits > context.Target.FloatThresholdBits) {
      context.Refuse(this.Id, RefusalReason.TargetCapability, $"no comparison of {type} that is cheaper than a floating-point one");
      return null;
    }

    var bounds = context.Flow?.Range(integer);
    var range = new Span(bounds is { } known ? (Int128)known.Min : IrOperators.Minimum(type), bounds is { } limits ? (Int128)limits.Max : IrOperators.Maximum(type));
    Func<Int128, bool> Testing(IrBinaryOp test) => number => Holds(image, integer, test, constant, type, number);
    var isEquality = op is IrBinaryOp.Equal or IrBinaryOp.NotEqual;
    var span = isEquality
      ? Where(range, Testing(IrBinaryOp.LessOrEqual)).Meet(Where(range, Testing(IrBinaryOp.GreaterOrEqual)))
      : Where(range, Testing(op));
    var result = Spell(integer, range, span, op);
    // A comparison evaluates the integer once, as the source does; a constant would not evaluate it at all.
    if (result is IrConst && !(IrShape.IsSideEffectFree(integer) && IrShape.IsTrapFree(integer))) {
      context.Refuse(this.Id, RefusalReason.Effects, "the integer may trap or have effects");
      return null;
    }

    if (result is IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } && integer is not IrLocalRef) {
      context.Refuse(this.Id, RefusalReason.Profitability, "an interval would compute the integer twice");
      return null;
    }

    return context.Certify(this.Id, result, string.Create(CultureInfo.InvariantCulture,
      $"{(op == IrBinaryOp.NotEqual ? "false" : "true")} for {(span.IsEmpty ? "none" : $"{span.First} to {span.Last}")} of {range.First} to {range.Last}"), "validated-rule");
  }

  /// <summary>The integer a number is computed from by monotone operations; <see langword="null"/> where one of them is none, or may give a NaN.</summary>
  private static Chain? Follow(IrExpr image) => image switch {
    IrConvert { Operand.Type: { IsWideInteger: true, IsEnum: false } from } conversion => new(conversion.Operand, conversion.Type == IrType.F32 || from.Bits == 64),
    IrConvert { Operand.Type.IsFloat: true } conversion when Follow(conversion.Operand) is { } inner => inner with { Rounds = inner.Rounds || conversion.Type == IrType.F32 },
    IrUnary { Op: IrUnaryOp.Negate } negation when Follow(negation.Operand) is { } inner => inner with { Rounds = true },
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Right: IrConst constant } sum when double.IsFinite(Number(constant)) => Computed(sum.Left),
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Left: IrConst constant } sum when double.IsFinite(Number(constant)) => Computed(sum.Right),
    IrBinary { Op: IrBinaryOp.Multiply or IrBinaryOp.Divide, Right: IrConst constant } product when IsFactor(constant) => Computed(product.Left),
    IrBinary { Op: IrBinaryOp.Multiply, Left: IrConst constant } product when IsFactor(constant) => Computed(product.Right),
    _ => null
  };

  private static Chain? Computed(IrExpr operand) => Follow(operand) is { } inner ? inner with { Rounds = true } : null;

  /// <summary>Whether a constant is a factor that keeps the order or turns it: neither 0, which an infinite operand makes a NaN of, nor infinite.</summary>
  private static bool IsFactor(IrConst constant) => double.IsFinite(Number(constant)) && Number(constant) != 0;

  private static bool Converts(IrExpr image) => image switch {
    IrConvert conversion => conversion.Operand.Type.IsWideInteger || Converts(conversion.Operand),
    IrUnary unary => Converts(unary.Operand),
    IrBinary binary => Converts(binary.Left) || Converts(binary.Right),
    _ => false
  };

  private static double Number(IrConst constant)
    => constant.Type == IrType.F32 ? BitConverter.Int32BitsToSingle((int)constant.Value) : BitConverter.Int64BitsToDouble(constant.Value);

  /// <summary>The value of the comparison for one integer, computed by the operations of the source.</summary>
  private static bool Holds(IrExpr image, IrExpr integer, IrBinaryOp op, IrConst threshold, IrType type, Int128 number) {
    var body = new IrBlock([new IrReturn(new IrBinary(op, With(image, integer, new IrConst(type, unchecked((long)number))), threshold))]);
    return (bool)IrInterpreter.Call(new IrModule("Threshold", [new IrFunction("Holds", true, IrType.Bool, [], [], body)]), "Holds", [])!;
  }

  private static IrExpr With(IrExpr image, IrExpr integer, IrExpr number) => ReferenceEquals(image, integer) ? number : image switch {
    IrUnary unary => unary with { Operand = With(unary.Operand, integer, number) },
    IrBinary { Right: IrConst } binary => new IrBinary(binary.Op, With(binary.Left, integer, number), binary.Right),
    IrBinary binary => new IrBinary(binary.Op, binary.Left, With(binary.Right, integer, number)),
    _ => (IrConvert)image with { Operand = With(((IrConvert)image).Operand, integer, number) }
  };

  /// <summary>The part of a range a monotone predicate holds for: all of it, none, or one side of the place where it changes.</summary>
  private static Span Where(Span range, Func<Int128, bool> holds) {
    var (atFirst, atLast) = (holds(range.First), holds(range.Last));
    if (atFirst == atLast)
      return atFirst ? range : new Span(range.First, range.First - 1);

    // The predicate is as at the first integer at low, and as at the last one at high.
    var (low, high) = (range.First, range.Last);
    while (high - low > 1) {
      var middle = low + (high - low) / 2;
      if (holds(middle) == atFirst)
        low = middle;
      else
        high = middle;
    }

    return atFirst ? range with { Last = low } : range with { First = high };
  }

  /// <summary>The comparison of an integer within a range that holds for a part of it; for <c>!=</c> the one that does not.</summary>
  private static IrExpr Spell(IrExpr integer, Span range, Span span, IrBinaryOp op) {
    IrExpr Compare(IrBinaryOp test, Int128 bound) => new IrBinary(test, integer, new IrConst(integer.Type, unchecked((long)bound)));
    var negated = op == IrBinaryOp.NotEqual;
    if (span.IsEmpty || span == range)
      return new IrConst(IrType.Bool, span.IsEmpty == negated ? 1 : 0);

    if (span.First == span.Last && op is IrBinaryOp.Equal or IrBinaryOp.NotEqual)
      return Compare(op, span.First);

    // A strict comparison of the source stays one.
    var strict = op is IrBinaryOp.Less or IrBinaryOp.Greater;
    if (span.First == range.First)
      return negated ? Compare(IrBinaryOp.Greater, span.Last) : strict ? Compare(IrBinaryOp.Less, span.Last + 1) : Compare(IrBinaryOp.LessOrEqual, span.Last);

    if (span.Last == range.Last)
      return negated ? Compare(IrBinaryOp.Less, span.First) : strict ? Compare(IrBinaryOp.Greater, span.First - 1) : Compare(IrBinaryOp.GreaterOrEqual, span.First);

    return negated
      ? new IrBinary(IrBinaryOp.LogicalOr, Compare(IrBinaryOp.Less, span.First), Compare(IrBinaryOp.Greater, span.Last))
      : new IrBinary(IrBinaryOp.LogicalAnd, Compare(IrBinaryOp.GreaterOrEqual, span.First), Compare(IrBinaryOp.LessOrEqual, span.Last));
  }

  private static IrBinaryOp Mirrored(IrBinaryOp op) => op switch {
    IrBinaryOp.Less => IrBinaryOp.Greater,
    IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
    IrBinaryOp.Greater => IrBinaryOp.Less,
    IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
    _ => op
  };

}
