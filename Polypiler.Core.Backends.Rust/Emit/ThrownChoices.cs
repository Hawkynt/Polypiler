using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// The choices one branch of which throws, <c>x ?? throw new ArgumentNullException()</c> and
/// <c>n == 0 ? [] : throw new ArgumentException()</c>. The branch that throws gives no value: it holds no
/// array, is never null and shares nothing, so the other branch alone says what the choice is.
/// </summary>
internal static class ThrownChoices {

  /// <summary>
  /// Whether a choice throws where the variable it gives is null, <c>x == null ? throw e : x</c> or
  /// <c>x != null ? x : throw e</c>: what it gives is never null, whatever the variable may hold.
  /// </summary>
  public static bool GuardsNull(IrConditional choice) => choice switch {
    { WhenTrue: IrThrowExpression, WhenFalse: IrLocalRef given } => Tested(choice.Condition) == given.Local,
    { WhenTrue: IrLocalRef given, WhenFalse: IrThrowExpression } => choice.Condition is IrUnary { Op: IrUnaryOp.LogicalNot, Operand: var test } && Tested(test) == given.Local,
    _ => false
  };

  /// <summary>The variable a test for null reads, one assigned in the test included; <see langword="null"/> for any other condition.</summary>
  private static IrLocal? Tested(IrExpr condition) => condition switch {
    IrIsNull test => Variable(test.Value),
    IrReferenceEquals { Left: IrNull } equality => Variable(equality.Right),
    IrReferenceEquals { Right: IrNull } equality => Variable(equality.Left),
    _ => null
  };

  private static IrLocal? Variable(IrExpr value) => value switch {
    IrLocalRef reference => reference.Local,
    IrBind bind => bind.Local,
    _ => null
  };

}
