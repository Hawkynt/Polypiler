using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Loops;

/// <summary>The step of a counter by a constant (#3370).</summary>
/// <param name="Counter">The variable.</param>
/// <param name="Amount">The constant added or subtracted; <see langword="null"/> for another operation with one.</param>
/// <param name="IsUp">Whether the constant is added.</param>
/// <param name="Traps">Whether the step throws where its type cannot hold the result.</param>
public sealed record LoopStep(IrLocal Counter, IrConst? Amount, bool IsUp, bool Traps) {

  /// <summary>Whether the step is one by one.</summary>
  public bool IsByOne => this.Amount is { } amount && amount == LoopCounters.One(amount.Type);

}

/// <summary>
/// The counters of loops (#3370): variables a loop steps by a constant at the end of every pass, and what the
/// statements of one write.
/// </summary>
public static class LoopCounters {

  /// <summary>The step a statement is, or <see langword="null"/>.</summary>
  /// <param name="statement">The statement.</param>
  public static LoopStep? StepOf(IrStmt statement) => statement switch {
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

  private static bool IsNumber(IrType type) => type.IsInteger || type.IsFloat;

  /// <summary>The number one of a type.</summary>
  /// <param name="type">The type.</param>
  public static IrConst One(IrType type) => new(type, type.IsFloat ? IrOperators.Bits(type, 1.0) : 1);

  private static LoopStep? StepTo(IrLocal local, IrExpr value) {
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
  private static LoopStep Moved(IrLocal local, IrConst amount, bool isUp, bool traps) {
    if (!amount.Type.IsSigned || amount.Type.IsFloat || amount.Value >= 0)
      return new(local, amount, isUp, traps);

    return amount.Value == (long)IrOperators.Minimum(amount.Type) ? new(local, null, isUp, traps) : new(local, amount with { Value = -amount.Value }, !isUp, traps);
  }

  /// <summary>Whether a <c>continue</c> in a statement goes on with the loop around it.</summary>
  /// <param name="statement">The statement.</param>
  public static bool Continues(IrStmt statement) => statement switch {
    IrContinue => true,
    IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence => false,
    _ => IrTree.Blocks(statement).Any(block => block.Statements.Any(Continues))
  };

  /// <summary>Whether a statement writes a variable, in a lambda too. The statements of a value only declare when they are written.</summary>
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

  /// <summary>The variables some statements write, those of the steps and the block values in them included.</summary>
  /// <param name="statements">The statements.</param>
  public static IEnumerable<IrLocal> Written(IEnumerable<IrStmt> statements) => statements.SelectMany(statement => statement switch {
    IrDeclare declaration => [declaration.Local],
    IrAssign assignment => [assignment.Local],
    _ => Enumerable.Empty<IrLocal>()
  }).Concat(statements.SelectMany(IrTree.Expressions).SelectMany(Written));

  /// <summary>The same with the elements of loops and what a catch or a scope holds, each of which may have the name of a variable outside.</summary>
  /// <param name="statements">The statements.</param>
  public static IEnumerable<IrLocal> WrittenOrDeclared(IReadOnlyList<IrStmt> statements) {
    var all = IrBodies.Statements(new IrBlock(statements)).ToList();
    return Written(all).Concat(all.SelectMany(Declared));
  }

  /// <summary>The variables an expression writes: those it steps or binds, and those of the block values in it.</summary>
  /// <param name="expression">The expression.</param>
  public static IEnumerable<IrLocal> Written(IrExpr expression) => IrTree.Nodes(expression).SelectMany(node => node switch {
    IrBlockValue value => Written(IrBodies.Statements(value.Body)),
    IrStep { Target: IrLocalRef stepped } => [stepped.Local],
    IrBind bind => [bind.Local],
    _ => []
  });

  /// <summary>The variables a statement brings into being, those of its blocks aside.</summary>
  /// <param name="statement">The statement.</param>
  public static IEnumerable<IrLocal> Declared(IrStmt statement) => statement switch {
    IrDeclare declaration => [declaration.Local],
    IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
    IrForEachSequence loop => [loop.Element],
    IrUsing scope => [scope.Resource],
    IrTry attempt => attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>(),
    _ => []
  };

}
