using Polypiler.Core.IR;

namespace Polypiler.Core.Recognize.Rules;

/// <summary>
/// Calls the single-precision function where its source widens a single-precision number, calls the double-precision one and
/// keeps the result rounded: <c>(float)Math.Sqrt((double)x)</c> is <c>MathF.Sqrt(x)</c> (#4615). Only for functions whose
/// result is the same bits either way.
/// </summary>
/// <remarks>
/// A root rounded to 53 bits and then to 24 is the root rounded to 24, as 53 is at least 2 · 24 + 2 (Figueroa, "When is double
/// rounding innocuous?", SIGNUM Newsletter 30(3), 1995). The integers next to a single-precision number are single-precision numbers.
/// </remarks>
public sealed class O0615MathCallNarrowing : ExpressionRule {

  /// <summary>Creates the rule.</summary>
  public O0615MathCallNarrowing() : base("O0615", "math function called in single precision") { }

  /// <inheritdoc/>
  protected override IrExpr? Recognize(IrExpr expression, RuleContext context) {
    if (!context.Target.NarrowMathCalls || expression is not IrConvert { Operand: IrIntrinsic { Arguments: [IrConvert { Operand: var argument } widened] } call } rounded
      || rounded.Type != IrType.F32 || call.Type != IrType.F64 || widened.Type != IrType.F64 || argument.Type != IrType.F32)
      return null;

    switch (call.Op) {
      case IrIntrinsicOp.Sqrt or IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling or IrIntrinsicOp.Truncate or IrIntrinsicOp.RoundEven:
      // The sign of a signalling NaN goes without quieting it, where the two conversions do: only of a computed number, which is never one.
      case IrIntrinsicOp.Abs when argument is IrBinary or IrConvert { Operand.Type.IsInteger: true }:
        return context.Certify(this.Id, new IrIntrinsic(call.Op, IrType.F32, [argument]), $"{call.Op} of a single-precision number", "validated-rule");
      case IrIntrinsicOp.Abs:
        context.Refuse(this.Id, RefusalReason.Contract, "Abs: a signalling NaN would stay one");
        return null;
      default:
        context.Refuse(this.Id, RefusalReason.Contract, $"{call.Op}: not exact");
        return null;
    }
  }

}
