using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Loops;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The counters of loops (#3370), those of <see cref="LoopCounters"/>. C++ leaves the overflow of a signed integer
/// undefined, so a step is its operator only where the condition of the loop shows that the result fits.
/// </summary>
internal static class CppCounters {

  /// <inheritdoc cref="LoopCounters.StepOf"/>
  public static LoopStep? StepOf(IrStmt statement) => LoopCounters.StepOf(statement);

  /// <summary>
  /// Whether the result of a step fits the type of its counter after every pass: a comparison that holds when
  /// the pass begins leaves room for it, and nothing but the step writes the counter.
  /// </summary>
  /// <param name="step">The step, by an amount.</param>
  /// <param name="condition">The condition of the loop.</param>
  /// <param name="pass">The statements of a pass without the step.</param>
  public static bool Fits(LoopStep step, IrExpr condition, IReadOnlyList<IrStmt> pass)
    => LeavesRoom(condition, step) && !pass.Prepend(new IrExprStmt(condition)).Any(statement => Writes(statement, step.Counter));

  /// <inheritdoc cref="LoopCounters.CounterOf"/>
  public static IrLocal? CounterOf(IrStmt statement) => LoopCounters.CounterOf(statement);

  /// <inheritdoc cref="LoopCounters.LoopOf"/>
  public static IrFor? LoopOf(IrStmt statement, IrLocal counter) => LoopCounters.LoopOf(statement, counter);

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

  /// <inheritdoc cref="LoopCounters.One"/>
  public static IrConst One(IrType type) => LoopCounters.One(type);

  /// <inheritdoc cref="LoopCounters.Continues"/>
  public static bool Continues(IrStmt statement) => LoopCounters.Continues(statement);

  /// <inheritdoc cref="LoopCounters.Writes"/>
  public static bool Writes(IrStmt statement, IrLocal local) => LoopCounters.Writes(statement, local);

  private static bool LeavesRoom(IrExpr condition, LoopStep step) => condition is IrBinary binary && (binary.Op == IrBinaryOp.LogicalAnd
    ? LeavesRoom(binary.Left, step) || LeavesRoom(binary.Right, step)
    : (IsCompared(binary.Left, step.Counter) && LeavesRoom(binary.Op, binary.Right, step))
      || (IsCompared(binary.Right, step.Counter) && LeavesRoom(Turned(binary.Op), binary.Left, step)));

  /// <summary>Whether a side of a comparison is the counter, or the counter as an <c>i64</c>, which keeps its value.</summary>
  private static bool IsCompared(IrExpr side, IrLocal counter) => (CppWideRanges.Leaf(side) ?? side) is IrLocalRef reference && reference.Local == counter;

  /// <summary>Whether a counter that compares so with a bound may be stepped; a bound of which nothing is known may be any number of its type.</summary>
  private static bool LeavesRoom(IrBinaryOp op, IrExpr bound, LoopStep step) {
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

}
