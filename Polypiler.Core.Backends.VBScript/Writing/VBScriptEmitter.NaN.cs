using System;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  // VBScript has no NaN (#3389). JavaScript reads one where an array has no element, as a conditional
  // of the element or NaN; an operation that turns it into an ordinary value takes that value here.
  private sealed partial class Writer {

    /// <summary>Whether a constant is a NaN.</summary>
    private static bool IsNaN(IrType type, long value)
      => type.Integral.IsFloat && double.IsNaN(IrOperators.Float(type.Integral, value));

    /// <summary>Whether an expression is a NaN or chooses one by a condition.</summary>
    private static bool MayChooseNaN(IrExpr expression) => expression switch {
      IrConst constant => IsNaN(constant.Type, constant.Value),
      IrConditional choice => MayChooseNaN(choice.WhenTrue) || MayChooseNaN(choice.WhenFalse),
      _ => false
    };

    /// <summary>
    /// <c>ToInt32</c> and <c>ToUint32</c> of a chosen NaN as those of 0, and a comparison with a chosen
    /// NaN as the choice of its answer: <c>(c ? a : NaN) &lt; b</c> is <c>c ? a &lt; b : false</c>. Any
    /// other expression stays as it is.
    /// </summary>
    private IrExpr WithoutNaN(IrExpr expression) {
      switch (expression) {
        case IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32 } conversion when MayChooseNaN(conversion.Arguments[0]):
          return conversion with { Arguments = [Replaced(conversion.Arguments[0], value => value, new IrConst(conversion.Arguments[0].Type, 0))] };
        case IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual or IrBinaryOp.Less or IrBinaryOp.LessOrEqual or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual } comparison:
          var answer = new IrConst(IrType.Bool, comparison.Op == IrBinaryOp.NotEqual ? 1 : 0);
          if (MayChooseNaN(comparison.Left) && comparison.Right is IrConst or IrLocalRef)
            return Replaced(comparison.Left, value => new IrBinary(comparison.Op, value, comparison.Right), answer);
          if (MayChooseNaN(comparison.Right) && comparison.Left is IrConst or IrLocalRef && !this.Disturbs(comparison.Right, comparison.Left))
            return Replaced(comparison.Right, value => new IrBinary(comparison.Op, comparison.Left, value), answer);
          break;
      }

      return expression;
    }

    private static IrExpr Replaced(IrExpr expression, Func<IrExpr, IrExpr> ordinary, IrConst forNaN) => expression switch {
      IrConst constant when IsNaN(constant.Type, constant.Value) => forNaN,
      IrConditional choice when MayChooseNaN(choice) => new IrConditional(choice.Condition, Replaced(choice.WhenTrue, ordinary, forNaN), Replaced(choice.WhenFalse, ordinary, forNaN)),
      _ => ordinary(expression)
    };

  }

}
