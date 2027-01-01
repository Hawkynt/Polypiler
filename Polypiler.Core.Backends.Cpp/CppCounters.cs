using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>The step of a counter by a constant (#3370).</summary>
/// <param name="Counter">The variable.</param>
/// <param name="Amount">The constant added or subtracted; <see langword="null"/> for another operation with one.</param>
/// <param name="IsUp">Whether the constant is added.</param>
/// <param name="Traps">Whether the step throws where its type cannot hold the result.</param>
internal sealed record CppStep(IrLocal Counter, IrConst? Amount, bool IsUp, bool Traps) {

  /// <summary>Whether the step is one by one.</summary>
  public bool IsByOne => this.Amount is { } amount && amount == CppCounters.One(amount.Type);

}

/// <summary>
/// The counters of loops (#3370): variables a loop steps by a constant at the end of every pass. C++ leaves
/// the overflow of a signed integer undefined, so a step is its operator only where the condition of the loop
/// shows that the result fits.
/// </summary>
internal static class CppCounters {

  /// <summary>The step a statement is, or <see langword="null"/>.</summary>
  /// <param name="statement">The statement.</param>
  public static CppStep? StepOf(IrStmt statement) => statement switch {
    IrExprStmt { Expression: IrStep { Target: IrLocalRef { Local: var local } } step } when IsNumber(local.Type) => new(local, One(local.Type), step.Increment, step.Trap),
    IrAssign { Local: var local, Value: var value } when IsNumber(local.Type) => StepTo(local, value),
    _ => null
  };

  /// <summary>
  /// Whether the last statement of a <c>while</c> is the step of its counter, which a <c>for</c> does after
  /// every pass: no <c>continue</c> skips it, and the condition names the counter.
  /// </summary>
  /// <param name="loop">The loop.</param>
  /// <param name="counter">The counter.</param>
  public static bool EndsWithStep(IrWhile loop, IrLocal counter)
    => loop.Body.Statements is [.., var last] && StepOf(last)?.Counter == counter && IrClosures.Named(loop.Condition).Contains(counter) && !loop.Body.Statements.Any(Continues);

  /// <summary>
  /// Whether the result of a step fits the type of its counter after every pass: a comparison that holds when
  /// the pass begins leaves room for it, and nothing but the step writes the counter.
  /// </summary>
  /// <param name="step">The step, by an amount.</param>
  /// <param name="condition">The condition of the loop.</param>
  /// <param name="pass">The statements of a pass without the step.</param>
  public static bool Fits(CppStep step, IrExpr condition, IReadOnlyList<IrStmt> pass)
    => LeavesRoom(condition, step) && !pass.Prepend(new IrExprStmt(condition)).Any(statement => Writes(statement, step.Counter));

  /// <summary>The variable the step of a loop steps, or <see langword="null"/> for what is no loop with a step.</summary>
  /// <param name="statement">The statement.</param>
  public static IrLocal? CounterOf(IrStmt statement) => statement switch {
    IrFor { Step.Statements: [var step] } => StepOf(step)?.Counter,
    IrWhile { Body.Statements: [.., var last] } => StepOf(last)?.Counter,
    _ => null
  };

  /// <summary>The loop a statement is with a variable as its counter, a <c>while</c> that ends with the step among them, or <see langword="null"/>.</summary>
  /// <param name="statement">The statement.</param>
  /// <param name="counter">The variable.</param>
  public static IrFor? LoopOf(IrStmt statement, IrLocal counter) => statement switch {
    IrFor { Step.Statements: [var step] } stepped when StepOf(step)?.Counter == counter => stepped,
    IrWhile tested when EndsWithStep(tested, counter) => new IrFor(tested.Condition, new IrBlock([.. tested.Body.Statements.SkipLast(1)]), new IrBlock([tested.Body.Statements[^1]])),
    _ => null
  };

  /// <summary>The variable a loop adds a number to at the end of every pass, a constant or any other, or <see langword="null"/>.</summary>
  /// <param name="statement">The statement.</param>
  public static IrLocal? MovedBy(IrStmt statement) => statement switch {
    IrFor { Step.Statements: [IrAssign step] } => Moved(step),
    IrWhile { Body.Statements: [.., IrAssign last] } => Moved(last),
    _ => null
  };

  private static IrLocal? Moved(IrAssign assignment) => assignment is { Local: var local, Value: IrBinary { Op: IrBinaryOp.Add, Left: IrLocalRef { Local: var moved } } } && local == moved && IsNumber(local.Type) ? local : null;

  /// <summary>
  /// The loop a statement is with a variable it steps by another one, a field or a number computed of such (#4864), or
  /// <see langword="null"/>: a <c>while</c> ends with the step and declares nothing the step reads, which a <c>for</c> would not see.
  /// </summary>
  /// <param name="statement">The statement.</param>
  /// <param name="counter">The variable.</param>
  public static IrFor? MovedLoopOf(IrStmt statement, IrLocal counter) {
    if (MovedBy(statement) != counter)
      return null;
    if (statement is not IrWhile { Condition: var condition, Body.Statements: var pass })
      return (IrFor)statement;

    var step = (IrAssign)pass[^1];
    var declared = pass.OfType<IrDeclare>().Select(declaration => declaration.Local).ToHashSet();
    return IrClosures.Named(condition).Contains(counter) && !pass.Any(Continues)
      && IrTree.Nodes(step.Value).All(node => node is IrConst or IrConstRef or IrBinary or IrConvert or IrFieldLoad or IrGlobalRef || node is IrLocalRef { Local: var read } && !declared.Contains(read))
      ? new IrFor(condition, new IrBlock([.. pass.SkipLast(1)]), new IrBlock([step])) : null;
  }

  private static bool IsNumber(IrType type) => type.IsInteger || type.IsFloat;

  /// <summary>The number one of a type.</summary>
  /// <param name="type">The type.</param>
  public static IrConst One(IrType type) => new(type, type.IsFloat ? IrOperators.Bits(type, 1.0) : 1);

  private static CppStep? StepTo(IrLocal local, IrExpr value) {
    // What is narrower than an int is computed in one; a conversion from floating point does not wrap around.
    var isNarrow = local.Type.IsInteger && local.Type.Bits < 32;
    if (isNarrow && value is IrConvert { Contract: IrConversion.Wrap, Operand.Type.IsInteger: true } narrowed)
      value = narrowed.Operand;
    if (value is not IrBinary { Right: IrConst amount } binary || !IsCounter(binary.Left, local, isNarrow))
      return null;

    return binary.Op switch {
      IrBinaryOp.Add or IrBinaryOp.AddChecked => Moved(local, amount, true, binary.Op == IrBinaryOp.AddChecked),
      IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked => Moved(local, amount, false, binary.Op == IrBinaryOp.SubtractChecked),
      IrBinaryOp.Multiply or IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical => new(local, null, true, false),
      _ => null
    };
  }

  private static bool IsCounter(IrExpr value, IrLocal local, bool isNarrow)
    => (isNarrow && value is IrConvert widened ? widened.Operand : value) is IrLocalRef reference && reference.Local == local;

  /// <summary>A step by an amount; one below zero goes the other way, but for the least number, which has no counterpart.</summary>
  private static CppStep Moved(IrLocal local, IrConst amount, bool isUp, bool traps) {
    if (!amount.Type.IsSigned || amount.Type.IsFloat || amount.Value >= 0)
      return new(local, amount, isUp, traps);

    return amount.Value == CppWideRanges.Range(amount.Type).Least ? new(local, null, isUp, traps) : new(local, amount with { Value = -amount.Value }, !isUp, traps);
  }

  /// <summary>Whether a <c>continue</c> in a statement goes on with the loop around it.</summary>
  /// <param name="statement">The statement.</param>
  public static bool Continues(IrStmt statement) => statement switch {
    IrContinue => true,
    IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence => false,
    _ => IrTree.Blocks(statement).Any(block => block.Statements.Any(Continues))
  };

  private static bool LeavesRoom(IrExpr condition, CppStep step) => condition is IrBinary binary && (binary.Op == IrBinaryOp.LogicalAnd
    ? LeavesRoom(binary.Left, step) || LeavesRoom(binary.Right, step)
    : (IsCompared(binary.Left, step.Counter) && LeavesRoom(binary.Op, binary.Right, step))
      || (IsCompared(binary.Right, step.Counter) && LeavesRoom(Turned(binary.Op), binary.Left, step)));

  /// <summary>Whether a side of a comparison is the counter, or the counter as an <c>i64</c>, which keeps its value.</summary>
  private static bool IsCompared(IrExpr side, IrLocal counter) => IsCounter(CppWideRanges.Leaf(side) ?? side, counter, false);

  /// <summary>Whether a counter that compares so with a bound may be stepped; a bound of which nothing is known may be any number of its type.</summary>
  private static bool LeavesRoom(IrBinaryOp op, IrExpr bound, CppStep step) {
    var (least, most) = CppWideRanges.Range(step.Counter.Type);
    var (from, to) = bound is IrConst constant ? (CppWideRanges.ValueOf(constant), CppWideRanges.ValueOf(constant)) : CppWideRanges.RangeOf(bound) ?? CppWideRanges.Range(bound.Type);
    var amount = CppWideRanges.ValueOf(step.Amount!);
    return step.IsUp
      ? op switch {
        IrBinaryOp.Less => to - 1 + amount <= most,
        IrBinaryOp.LessOrEqual or IrBinaryOp.Equal => to + amount <= most,
        _ => false
      }
      : op switch {
        IrBinaryOp.Greater => from + 1 - amount >= least,
        IrBinaryOp.GreaterOrEqual or IrBinaryOp.Equal => from - amount >= least,
        _ => false
      };
  }

  private static IrBinaryOp Turned(IrBinaryOp op) => op switch {
    IrBinaryOp.Less => IrBinaryOp.Greater,
    IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
    IrBinaryOp.Greater => IrBinaryOp.Less,
    IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
    _ => op
  };

  /// <summary>Whether a statement writes a variable, in a lambda too. The statements of a value only declare when they are written (<see cref="CppInPlace"/>).</summary>
  /// <param name="statement">The statement.</param>
  /// <param name="local">The variable.</param>
  public static bool Writes(IrStmt statement, IrLocal local) => Statements(statement).Any(inner => inner is IrAssign assign && assign.Local == local)
    || IrTree.Nodes(statement).Any(node => node switch {
      IrStep { Target: IrLocalRef target } => target.Local == local,
      IrBind bind => bind.Local == local,
      IrRef reference => IrReferences.Root(reference.Place) == local,
      IrLambda lambda => Writes(lambda.Body, local),
      _ => false
    });

  private static IEnumerable<IrStmt> Statements(IrStmt statement)
    => (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement).SelectMany(nested => nested.Statements)).SelectMany(Statements).Prepend(statement);

}
