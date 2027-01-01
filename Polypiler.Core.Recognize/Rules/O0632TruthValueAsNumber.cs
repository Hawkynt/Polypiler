using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Recognize.Rules;

/// <summary>
/// O0632: a choice between a number and the number a constant away becomes a sum with the truth value, where the target
/// says that is cheaper than a branch (<see cref="RuleTarget.TruthValues"/>): <c>if (c) n = n + 1</c>, <c>c ? n + 1 : n</c>
/// and <c>n + (c ? 1 : 0)</c> are <c>n + (int)c</c>.
/// <para>
/// A distance of 1 needs the truth value alone; one of a power of two a shift and one below zero a subtraction or a
/// negation, which only a target that takes them gets (<see cref="TruthValueForm.Scaled"/>). The condition is one
/// comparison or a variable, runs once and may trap, as before; it must have no effect, as the number is read before it
/// now. The number is a variable of the function, whose store of the value it holds already nobody sees.
/// A floating-point number is left alone: adding zero to <c>-0</c> gives <c>0</c>.
/// </para>
/// </summary>
public sealed class O0632TruthValueAsNumber : IrRule {

  /// <summary>Creates the rule.</summary>
  public O0632TruthValueAsNumber() : base("O0632", "truth value as the number 0 or 1") { }

  /// <inheritdoc/>
  public override bool TryApply(IrExpr expression, RuleContext context, [NotNullWhen(true)] out IrExpr? replacement) {
    replacement = context.Target.TruthValues is { Scaled: true } form ? this.Sum(expression, form, context) : null;
    return replacement is not null;
  }

  /// <inheritdoc/>
  public override bool TryApply(IReadOnlyList<IrStmt> statements, int index, RuleContext context, [NotNullWhen(true)] out StatementRewrite? rewrite) {
    rewrite = null;
    if (context.Target.TruthValues is not { } form)
      return false;

    var (assign, value) = statements[index] switch {
      IrIf { Else: null or { Statements.Count: 0 }, Then.Statements: [IrAssign step] } conditional => (step, this.Chosen(conditional.Condition, step.Value, new IrLocalRef(step.Local), form, context)),
      // A variable that keeps the sum; where the target takes the truth value everywhere, the expression alone is asked.
      IrAssign { Value: IrConditional or IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } } step when !form.Scaled && IrShape.Reads(step.Value, step.Local) => (step, this.Sum(step.Value, form, context)),
      _ => (null, null)
    };
    if (assign is null || value is null)
      return false;

    rewrite = new(1, [assign with { Value = value }]);
    return true;
  }

  private IrExpr? Sum(IrExpr expression, TruthValueForm form, RuleContext context) => expression switch {
    IrConditional choice => this.Chosen(choice.Condition, choice.WhenTrue, choice.WhenFalse, form, context),
    IrBinary binary => this.Operand(binary, form, context),
    _ => null
  };

  /// <summary><c>c ? n + k : n</c>, or with the two the other way round.</summary>
  private IrExpr? Chosen(IrExpr condition, IrExpr whenTrue, IrExpr whenFalse, TruthValueForm form, RuleContext context) {
    var (distance, number) = (Distance(whenTrue, whenFalse), whenFalse);
    if (distance is null)
      (distance, number, condition) = (Distance(whenFalse, whenTrue), whenTrue, Inverted(condition));

    return distance is { } k && this.Accepts(condition, k, number.Type, form, context)
      ? this.Proven(condition, new IrBinary(IrBinaryOp.Add, number, Images.Constant(number.Type, k)), number, truth => Moved(number, truth, k), k, context) : null;
  }

  /// <summary>A choice between 0 and another constant as an operand of an addition, a subtraction or an operation on bits.</summary>
  private IrExpr? Operand(IrBinary binary, TruthValueForm form, RuleContext context) {
    if (binary.Op is not (IrBinaryOp.Add or IrBinaryOp.Subtract) && !(form.Scaled && binary.Op is (IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor)))
      return null;

    if (this.Constants(binary.Right, form, context) is { } right)
      return binary with { Right = right };

    return this.Constants(binary.Left, form, context) is { } left ? binary with { Left = left } : null;
  }

  private IrExpr? Constants(IrExpr operand, TruthValueForm form, RuleContext context) {
    if (operand is not IrConditional choice || !Images.IsConstant(choice.WhenTrue, out var whenTrue) || !Images.IsConstant(choice.WhenFalse, out var whenFalse) || whenTrue != 0 && whenFalse != 0)
      return null;

    var (condition, k) = whenFalse == 0 ? (choice.Condition, whenTrue) : (Inverted(choice.Condition), whenFalse);
    var type = choice.Type;
    return k != 0 && this.Accepts(condition, k, type, form, context)
      ? this.Proven(condition, Images.Constant(type, k), Images.Constant(type, 0), truth => k < 0 ? new IrUnary(IrUnaryOp.Negate, Scaled(truth, k)) : Scaled(truth, k), k, context) : null;
  }

  /// <summary>How far a number lies from a variable, <c>n + k</c> or <c>n - k</c>; <see langword="null"/> for any other pair.</summary>
  private static long? Distance(IrExpr moved, IrExpr number)
    => number is IrLocalRef { Type: { IsInteger: true, IsEnum: false } type } && moved is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } sum && sum.Type == type
      && IrShape.Same(sum.Left, number) && Images.IsConstant(sum.Right, out var k) && k != 0
      ? sum.Op == IrBinaryOp.Add ? k : IrOperators.Wrap(type, unchecked(-k)) : null;

  /// <summary>Whether the target takes the sum in the place of the choice; a refusal says which condition failed.</summary>
  private bool Accepts(IrExpr condition, long k, IrType type, TruthValueForm form, RuleContext context) {
    if (!type.IsInteger || type.IsEnum || type.IsVolatile)
      return false;

    if (type.Bits > form.WidestBits || type.Bits < 32) {
      context.Refuse(this.Id, RefusalReason.TargetCapability, $"no conversion of a truth value to {type} that is cheaper than a branch");
      return false;
    }

    if (k != 1 && !(form.Scaled && BitOperations.IsPow2(Magnitude(k)))) {
      context.Refuse(this.Id, RefusalReason.Profitability, string.Create(CultureInfo.InvariantCulture, $"the values are {k} apart"));
      return false;
    }

    if (condition is not (IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } or IrLocalRef or IrUnary { Op: IrUnaryOp.LogicalNot, Operand: IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual } or IrLocalRef })) {
      context.Refuse(this.Id, RefusalReason.Profitability, "the condition is more than one comparison");
      return false;
    }

    if (!IrShape.IsSideEffectFree(condition)) {
      context.Refuse(this.Id, RefusalReason.Effects, "the condition has effects");
      return false;
    }

    if (!form.OnlyInLoops || context.Frames.Any(frame => frame.Owner is IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence))
      return true;

    context.Refuse(this.Id, RefusalReason.Profitability, "outside a loop");
    return false;
  }

  /// <summary>
  /// The replacement, where a solver shows that the choice and the sum are equal for either truth value and every number. The
  /// condition stands in the proof as a variable: both forms compute it once, whatever it reads.
  /// </summary>
  private IrExpr? Proven(IrExpr condition, IrExpr whenTrue, IrExpr whenFalse, System.Func<IrExpr, IrExpr> sum, long k, RuleContext context) {
    var type = whenTrue.Type;
    var truth = new IrLocalRef(new("condition", IrType.Bool));
    return context.Confirm(this.Id, new IrConditional(truth, whenTrue, whenFalse), sum(new IrConvert(type, truth)), string.Create(CultureInfo.InvariantCulture, $"{type}, {k} apart")) is null
      ? null : sum(new IrConvert(type, condition));
  }

  private static IrBinary Moved(IrExpr number, IrExpr truth, long k) => new(k < 0 ? IrBinaryOp.Subtract : IrBinaryOp.Add, number, Scaled(truth, k));

  /// <summary>A truth value times the magnitude of a power of two.</summary>
  private static IrExpr Scaled(IrExpr truth, long k)
    => Magnitude(k) == 1 ? truth : new IrBinary(IrBinaryOp.ShiftLeft, truth, new IrConst(IrType.I32, BitOperations.TrailingZeroCount(k)));

  private static ulong Magnitude(long k) => k < 0 ? unchecked((ulong)-k) : (ulong)k;

  /// <summary>The condition that holds where another one does not. A comparison of floating-point numbers has no opposite operator, as neither holds for NaN.</summary>
  private static IrExpr Inverted(IrExpr condition) => condition switch {
    IrUnary { Op: IrUnaryOp.LogicalNot } not => not.Operand,
    IrBinary { Op: IrBinaryOp.Equal } equal => equal with { Op = IrBinaryOp.NotEqual },
    IrBinary { Op: IrBinaryOp.NotEqual } different => different with { Op = IrBinaryOp.Equal },
    IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual, Left.Type.IsInteger: true } comparison => comparison with {
      Op = comparison.Op switch {
        IrBinaryOp.Less => IrBinaryOp.GreaterOrEqual,
        IrBinaryOp.LessOrEqual => IrBinaryOp.Greater,
        IrBinaryOp.Greater => IrBinaryOp.LessOrEqual,
        _ => IrBinaryOp.Less
      }
    },
    _ => new IrUnary(IrUnaryOp.LogicalNot, condition)
  };

}
