using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// A loop that measures how far two runs of bytes are equal (#4909), <c>while (n &lt; max &amp;&amp; a[x + n] == b[y + n]) ++n</c>, the inner
/// loop of an LZ compressor. Nothing but the count changes in it, so that the count may be moved on in front of it.
/// </summary>
/// <param name="Count">The variable that counts, an <c>i32</c>.</param>
/// <param name="Limit">What the count stays below. It has no effect, but may throw: the loop computes it first as well.</param>
/// <param name="Left">The bytes on the left of the comparison.</param>
/// <param name="Right">The bytes on the right of it.</param>
internal sealed record JvmMatchLoop(IrLocal Count, IrExpr Limit, JvmMatchLoop.Side Left, JvmMatchLoop.Side Right) {

  /// <summary>One of the two runs. Computing both parts has no effect and throws nothing.</summary>
  /// <param name="Bytes">An array, a view or a list of bytes.</param>
  /// <param name="Start">Where the run starts, an integer of 32 or 64 bits.</param>
  internal readonly record struct Side(IrExpr Bytes, IrExpr Start);

  /// <summary>Reads a loop.</summary>
  /// <param name="condition">The condition.</param>
  /// <param name="body">The body.</param>
  /// <param name="step">The step of a <c>for</c>; <see langword="null"/> for a <c>while</c>.</param>
  /// <param name="isReceiver">Whether a variable is the object a method was called on, which is never null.</param>
  /// <returns>The parts of the loop; <see langword="null"/> for a loop that does anything else.</returns>
  public static JvmMatchLoop? Of(IrExpr condition, IrBlock body, IrBlock? step, Func<IrLocal, bool> isReceiver) {
    if (condition is not IrBinary { Op: IrBinaryOp.LogicalAnd, Left: IrBinary bound, Right: IrBinary { Op: IrBinaryOp.Equal } equal }
      || Flat(body).Concat(step is null ? [] : Flat(step)).Take(2).ToList() is not [var only]
      || CountOf(only) is not { } count)
      return null;

    var limit = bound switch {
      { Op: IrBinaryOp.Less } when IsCount(bound.Left, count) => bound.Right,
      { Op: IrBinaryOp.Greater } when IsCount(bound.Right, count) => bound.Left,
      _ => null
    };
    return limit is not null && IsSteady(limit, count, isReceiver, true)
      && SideOf(equal.Left, count, isReceiver) is { } left && SideOf(equal.Right, count, isReceiver) is { } right
      && left.Bytes.Type.Element == right.Bytes.Type.Element
      ? new(count, limit, left, right)
      : null;
  }

  /// <summary>
  /// Whether the loop around this one tries one place after the other, <c>for (…; ++x)</c>, as a search through a whole window
  /// does. Nearly all of these places differ in the first byte, those a table of hashes names seldom do.
  /// </summary>
  /// <param name="around">The nearest loop around this one, a <c>for</c> or a <c>while</c>, whose last statement is the step then; <see langword="null"/> where there is none.</param>
  public bool IsScan(IrStmt? around) {
    var steps = around switch {
      IrFor loop => Flat(loop.Step),
      IrWhile loop => Flat(loop.Body).TakeLast(1),
      _ => []
    };
    return steps.Select(MovedByOne).OfType<IrLocal>().Any(place => IrTree.Nodes(this.Left.Start).Concat(IrTree.Nodes(this.Right.Start)).Any(node => node is IrLocalRef variable && ReferenceEquals(variable.Local, place)));
  }

  /// <summary>The variable a statement adds 1 to or takes 1 from.</summary>
  private static IrLocal? MovedByOne(IrStmt statement) => statement switch {
    IrExprStmt { Expression: IrStep { Target: IrLocalRef variable } } => variable.Local,
    IrAssign { Value: IrBinary { Op: IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked } difference } assign when IsCount(difference.Left, assign.Local) && IsOne(difference.Right) => assign.Local,
    _ => Increased(statement)
  };

  private static IEnumerable<IrStmt> Flat(IrBlock block) => block.Statements.SelectMany(statement => statement is IrBlock inner ? Flat(inner) : [statement]);

  /// <summary>The <c>i32</c> variable a statement adds 1 to, and does nothing else. Below its limit the count never overflows.</summary>
  private static IrLocal? CountOf(IrStmt statement) => Increased(statement) is { } count && count.Type == IrType.I32 ? count : null;

  private static IrLocal? Increased(IrStmt statement) => statement switch {
    IrAssign { Value: IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.AddChecked } sum } assign when (IsCount(sum.Left, assign.Local) && IsOne(sum.Right)) || (IsOne(sum.Left) && IsCount(sum.Right, assign.Local)) => assign.Local,
    IrExprStmt { Expression: IrStep { Increment: true, Target: IrLocalRef variable } } => variable.Local,
    _ => null
  };

  private static bool IsOne(IrExpr value) => value is IrConst { Value: 1 };

  private static bool IsCount(IrExpr value, IrLocal count) => value is IrLocalRef variable && ReferenceEquals(variable.Local, count);

  /// <summary>The run an operand of the comparison reads at the count; conversions that keep every number do not matter to what is equal.</summary>
  private static Side? SideOf(IrExpr operand, IrLocal count, Func<IrLocal, bool> isReceiver) {
    while (operand is IrConvert { Type: var wide, Operand: var narrow } && wide.IsInteger && narrow.Type.IsInteger && IrOperators.Contains(wide, narrow.Type))
      operand = narrow;

    var (bytes, index) = operand switch {
      IrArrayLoad load => (load.Array, load.Index),
      IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, var at] } => (list, at),
      _ => (null, null)
    };
    return bytes is not null && IsBytes(bytes.Type) && IsSteady(bytes, count, isReceiver, false)
      && StartOf(index!, count) is { } start && IsSteady(start, count, isReceiver, false)
      ? new(bytes, start)
      : null;
  }

  private static bool IsBytes(IrType type) => !type.IsVolatile && (type.Element == IrType.U8 || type.Element == IrType.I8);

  /// <summary>
  /// What an index adds to the count: <c>x</c> of <c>x + n</c>, as a number of 32 bits where it was widened from one. A sum that
  /// wraps around, or does not fit where it is checked, is an index of nothing and left to the loop.
  /// </summary>
  private static IrExpr? StartOf(IrExpr index, IrLocal count) {
    if (IsCount(index, count))
      return new IrConst(IrType.I32, 0);
    if (index is IrConvert { Operand: IrBinary { Type: var wide } sum } && index.Type == IrType.I32 && wide == IrType.I64)
      index = sum;
    if (index is not IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.AddChecked } both || (both.Type != IrType.I32 && both.Type != IrType.I64))
      return null;

    return IsCount(Narrow(both.Right), count) ? Narrow(both.Left) : IsCount(Narrow(both.Left), count) ? Narrow(both.Right) : null;

    static IrExpr Narrow(IrExpr value) => value is IrConvert { Operand: { } inner } && value.Type == IrType.I64 && inner.Type == IrType.I32 ? inner : value;
  }

  /// <summary>Whether an expression has the same value in every pass and no effect; where <paramref name="mayThrow"/> is not set, also that it throws nothing.</summary>
  private static bool IsSteady(IrExpr value, IrLocal count, Func<IrLocal, bool> isReceiver, bool mayThrow) => value switch {
    IrConst or IrConstRef => true,
    IrLocalRef variable => !ReferenceEquals(variable.Local, count),
    IrGlobalRef { Global.IsVolatile: false } => true,
    IrFieldLoad { Field.IsVolatile: false, Target: IrLocalRef { Local: var target } } => isReceiver(target),
    IrConvert { Type.IsInteger: true, Operand: { Type.IsInteger: true } narrow, Contract: var contract } => contract == IrConversion.Wrap && IsSteady(narrow, count, isReceiver, mayThrow),
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply, Type.IsInteger: true } binary => IsSteady(binary.Left, count, isReceiver, mayThrow) && IsSteady(binary.Right, count, isReceiver, mayThrow),
    IrArrayLength length => mayThrow && IsSteady(length.Array, count, isReceiver, mayThrow),
    IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var list] } => mayThrow && IsSteady(list, count, isReceiver, mayThrow),
    _ => false
  };

}
