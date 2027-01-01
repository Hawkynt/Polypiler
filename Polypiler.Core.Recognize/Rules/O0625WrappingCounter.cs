using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Recognize.Rules;

/// <summary>
/// Advances a ring index with a comparison: <c>(i + 1) % n</c> with <c>0 ≤ i &lt; n</c> is <c>i + 1</c> or, where that is
/// <c>n</c>, 0; and <c>(i + k) % n</c> with <c>0 ≤ k ≤ n</c> is <c>i + k</c>, less <c>n</c> where it reaches it (#4625).
/// </summary>
/// <remarks>
/// That the index is below the size comes from the flow of the function, or from the index itself: a variable that
/// holds 0 and its own advances, each reduced by a size that never changes, is below it wherever the size is above 0.
/// </remarks>
public sealed class O0625WrappingCounter : ExpressionRule {

  /// <summary>Creates the rule.</summary>
  public O0625WrappingCounter() : base("O0625", "ring index advanced by a comparison") { }

  /// <inheritdoc/>
  protected override IrExpr? Recognize(IrExpr expression, RuleContext context) {
    if (context.Target.WrapByComparisonBits == 0 || expression is not IrBinary { Op: IrBinaryOp.Remainder, Left: IrBinary { Op: IrBinaryOp.Add } sum } remainder
      || !remainder.Type.IsInteger || remainder.Type.IsEnum || remainder.Type.Bits < 32 || sum.Type != remainder.Type)
      return null;

    var size = remainder.Right;
    if (Advance(sum) is not var (index, step) || !IsPlain(size) || !IsPlain(step) || context.Flow is not { } flow)
      return null;

    if (remainder.Type.Bits > context.Target.WrapByComparisonBits)
      return this.Refuse(context, RefusalReason.TargetCapability, $"no comparison of {remainder.Type} that is cheaper than a remainder");

    if (size is IrConst { Value: var fixedSize } && BigInteger.Abs(fixedSize).IsPowerOfTwo)
      return this.Refuse(context, RefusalReason.Profitability, "the remainder by a power of two is a mask");

    // The remainder by 0 fails, and a comparison would not.
    if (flow.Range(size) is not { } sizes || sizes.Min.Sign <= 0)
      return this.Refuse(context, RefusalReason.TrapOrder, "the size may be 0 or below");

    if (flow.Range(step) is not { } steps || steps.Min.Sign < 0 || steps.Max > sizes.Min && flow.Decide(new IrBinary(IrBinaryOp.LessOrEqual, step, size)) != true)
      return this.Refuse(context, RefusalReason.Bounds, "the step is not known to be from 0 to the size");

    if (!IsBelow(index, size, sizes, flow) && !Holds(index, size, sizes, context, flow))
      return this.Refuse(context, RefusalReason.Bounds, "the index is not known to be from 0 to below the size");

    // An index below the size and a step of 1 reach the size at most, which the type holds.
    var one = step is IrConst { Value: 1 };
    if (!one && sizes.Max - 1 + steps.Max > IrOperators.Maximum(remainder.Type))
      return this.Refuse(context, RefusalReason.Bounds, "the sum may overflow");

    return context.Certify(this.Id, Advanced(index, step, sum, size), one ? "an index advanced by 1" : "an index advanced by at most its size", "validated-rule");
  }

  /// <summary>The index after its step, the comparison of two constants made here: <c>(i + 7) % 24</c> is <c>i &gt;= 17 ? i - 17 : i + 7</c>.</summary>
  private static IrExpr Advanced(IrLocalRef index, IrExpr step, IrBinary sum, IrExpr size) {
    if (step is IrConst { Value: 0 } || IrShape.Same(step, size))
      return index;

    var one = step is IrConst { Value: 1 };
    if (step is IrConst distance && size is IrConst end) {
      var rest = new IrConst(end.Type, end.Value - distance.Value);
      return one
        ? new IrConditional(new IrBinary(IrBinaryOp.Equal, index, rest), new IrConst(end.Type, 0), sum)
        : new IrConditional(new IrBinary(IrBinaryOp.GreaterOrEqual, index, rest), new IrBinary(IrBinaryOp.Subtract, index, rest), sum);
    }

    return one
      ? new IrConditional(new IrBinary(IrBinaryOp.Equal, sum, size), new IrConst(size.Type, 0), sum)
      : new IrConditional(new IrBinary(IrBinaryOp.GreaterOrEqual, sum, size), new IrBinary(IrBinaryOp.Subtract, sum, size), sum);
  }

  private IrExpr? Refuse(RuleContext context, RefusalReason reason, string detail) {
    context.Refuse(this.Id, reason, detail);
    return null;
  }

  /// <summary>The index and the step of a sum: the variable, and the constant or the other variable beside it.</summary>
  private static (IrLocalRef Index, IrExpr Step)? Advance(IrBinary sum) => (sum.Left, sum.Right) switch {
    (IrLocalRef index, var step) => (index, step),
    (var step, IrLocalRef index) => (index, step),
    _ => null
  };

  /// <summary>Whether a value can be read again at no cost and with no effect.</summary>
  private static bool IsPlain(IrExpr value) => value is IrConst or IrLocalRef;

  private static bool IsBelow(IrExpr index, IrExpr size, (BigInteger Min, BigInteger Max) sizes, IRuleFacts flow)
    => flow.Range(index) is { } range && range.Min.Sign >= 0
      && (range.Max < sizes.Min || flow.Decide(new IrBinary(IrBinaryOp.Less, index, size)) == true);

  /// <summary>
  /// Whether every value an index is ever given is from 0 to below a size that never changes. The size is above 0 here, so it
  /// was whenever the index was written: it is a constant, a parameter nothing writes, or a variable the body declares once.
  /// </summary>
  private static bool Holds(IrLocalRef index, IrExpr size, (BigInteger Min, BigInteger Max) sizes, RuleContext context, IRuleFacts flow) {
    var function = context.Function;
    if (function.Parameters.Contains(index.Local) || size is IrLocalRef { Local: var bound } && !(context.IsStable(bound) && IsEverywhere(bound, function)))
      return false;

    if (IrReferences.Bound(function).Count > 0 || IrClosures.Captured(function.Body).Contains(index.Local) || IrStatements.AllExpressions(function.Body).SelectMany(IrShape.Nodes).Any(node => node switch {
      IrStep { Target: IrLocalRef target } => target.Local == index.Local,
      IrBind bind => bind.Local == index.Local,
      IrIntrinsic { Op: IrIntrinsicOp.AddressOf, Arguments: [IrLocalRef target] } => target.Local == index.Local || size is IrLocalRef limit && target.Local == limit.Local,
      _ => false
    }))
      return false;

    var values = Values(function.Body, index.Local);
    return values is not null && values.All(value => value switch {
      IrLocalRef start => context.IsStable(start.Local) && IsEverywhere(start.Local, function) && IsBelow(start, size, sizes, flow),
      IrConst constant => IrOperators.Number(constant.Type, constant.Value) is var number && number >= 0 && number < sizes.Min,
      IrBinary { Op: IrBinaryOp.Remainder } reduced when IrShape.Same(reduced.Right, size) => !reduced.Type.IsSigned || reduced.Left is IrBinary { Op: IrBinaryOp.Add } sum
        && Advance(sum) is var (own, step) && own.Local == index.Local && step is IrConst { Value: >= 0 and var distance }
        && (distance == 1 || sizes.Max - 1 + distance <= IrOperators.Maximum(reduced.Type)),
      _ => false
    });
  }

  /// <summary>Whether a variable of one value has it once in a call: a parameter, or a variable no loop declares again.</summary>
  private static bool IsEverywhere(IrLocal local, IrFunction function)
    => function.Parameters.Contains(local) || function.Body.Statements.Any(statement => statement is IrDeclare declare && declare.Local == local);

  /// <summary>Every value the statements of a body give a variable; <see langword="null"/> where one gives it a value this does not show.</summary>
  private static List<IrExpr>? Values(IrBlock body, IrLocal local) {
    var values = new List<IrExpr>();
    foreach (var statement in IrStatements.Executed(body))
      switch (statement) {
        case IrAssign assign when assign.Local == local:
          values.Add(assign.Value);
          break;
        case IrDeclare declare when declare.Local == local:
          if (declare.Initializer is null)
            return null;

          values.Add(declare.Initializer);
          break;
        case IrForEachCollection loop when loop.Element == local || loop.Value == local:
        case IrForEachSequence sequence when sequence.Element == local:
        case IrTry attempt when attempt.Catches.Any(clause => clause.Local == local):
          return null;
      }

    return values;
  }

}
