using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>A new list a counted loop appends to (#3604).</summary>
/// <param name="List">The list, as the first append names it.</param>
/// <param name="End">The end of the counter, which starts at 0: an integer constant, a length, the smaller of two, a variable, or a given number and zero, whichever is greater.</param>
/// <param name="Step">What the counter is raised by after every pass.</param>
/// <param name="Appends">The least number of appends in a pass that comes to its end.</param>
internal sealed record CppReserve(IrLocalRef List, IrExpr End, long Step, int Appends);

/// <summary>
/// The lists a <c>reserve</c> in front of a loop saves from growing pass by pass (#3604). It changes nothing the
/// program sees, but asks for all of the memory at once: a number the program is only given may be far above
/// what the loop appends before it throws, so the end is one that something of that length exists for, or a
/// small constant. A given number is one only where no pass can do anything but append (#3750). A pass appends what stands
/// in it, what a loop between constants in it does in all of its passes, and what both branches of a condition do (#4667).
/// </summary>
internal static class CppReserves {

  /// <summary>The greatest constant that counts as a small one, for an end and for a step.</summary>
  private const long Most = 65536;

  /// <summary>The new lists a loop appends to in every pass, in the order of their first appends.</summary>
  /// <param name="before">The statements in front of the loop in its block.</param>
  /// <param name="counter">The counter.</param>
  /// <param name="first">The value the counter starts with.</param>
  /// <param name="loop">The loop.</param>
  public static IEnumerable<CppReserve> Of(IReadOnlyList<IrStmt> before, IrLocal counter, IrExpr first, IrFor loop) {
    var statements = IrBodies.Statements(loop.Body).ToList();
    if (!counter.Type.IsInteger || statements.Any(statement => statement is IrBreak or IrContinue or IrReturn) || EndOf(before, counter, first, loop) is not var (end, step))
      return [];

    var most = Passes(counter, first, loop) is { } passes ? Most / Math.Max(passes, 1) : Most;
    return statements.Select(Appended).OfType<IrLocalRef>().GroupBy(list => list.Local)
      .Where(appends => IsNew(appends.Key, before) && !IsLost(appends.Key, loop) && !IrTree.Nodes(end).Any(node => node is IrLocalRef { Local: var named } && named == appends.Key))
      .Select(appends => new CppReserve(appends.First(), end, step, AppendsOf(loop.Body, appends.Key, most)))
      .Where(reserve => reserve.Appends > 0);
  }

  /// <summary>The end of a counter from 0 and what it is raised by; the number of passes and 1 for a loop between other constants.</summary>
  private static (IrExpr End, long Step)? EndOf(IReadOnlyList<IrStmt> before, IrLocal counter, IrExpr first, IrFor loop) {
    if (first is not IrConst { Value: 0 }
      || CppCounters.StepOf(loop.Step.Statements[0]) is not { IsUp: true, Amount.Value: > 0 and <= Most and var step }
      || loop.Condition is not IrBinary { Op: IrBinaryOp.Less, Left: var compared, Right: var bound } || Whole(compared) is not IrLocalRef { Local: var tested } || tested != counter)
      return Passes(counter, first, loop) is { } passes ? (new IrConst(IrType.I32, passes), 1) : null;

    var end = Whole(bound);
    if (IsKnown(end, before))
      return (end, step);

    end = Kept(bound);
    if (!IsGiven(end, counter) || !AreCertain(loop.Body.Statements))
      return null;

    // A number below zero is no pass; as a size it would be a very great one.
    return (end.Type.IsSigned ? new IrIntrinsic(IrIntrinsicOp.Max, end.Type, [end, new IrConst(end.Type, 0)]) : end, step);
  }

  /// <summary>
  /// How often a loop from one constant to another by a third runs, if nothing ends it before; <see langword="null"/> for any other
  /// loop, one that writes its counter itself, and more than <see cref="Most"/> passes.
  /// </summary>
  private static long? Passes(IrLocal counter, IrExpr first, IrFor loop) {
    if (counter.Type is not { IsInteger: true, IsEnum: false, Bits: >= 32 } || CppCounters.StepOf(loop.Step.Statements[0]) is not { Amount.Value: > 0 and <= Most and var step } moved || moved.Counter != counter
      || loop.Condition is not IrBinary { Op: var op, Left: var compared, Right: var bound } || Whole(compared) is not IrLocalRef { Local: var tested } || tested != counter
      || CppWholeNumbers.Number(first, CppWholeNumbers.NoConstants) is not { } from || CppWholeNumbers.Number(Whole(bound), CppWholeNumbers.NoConstants) is not { } to
      || CppWholeNumbers.WrittenOrDeclared(loop.Body.Statements).Contains(counter))
      return null;

    // Without a sign no number is below zero, where a loop down may end.
    var distance = (op, moved.IsUp) switch {
      (IrBinaryOp.Less, true) => to - from,
      (IrBinaryOp.LessOrEqual, true) => to - from + 1,
      (IrBinaryOp.Greater, false) when counter.Type.IsSigned => from - to,
      (IrBinaryOp.GreaterOrEqual, false) when counter.Type.IsSigned => from - to + 1,
      _ => double.NaN
    };
    var passes = Math.Ceiling(distance / step);
    return passes <= Most ? (long)Math.Max(passes, 0) : null;
  }

  /// <summary>The least number of appends to a list in a block that comes to its end, and no more than a given number.</summary>
  private static int AppendsOf(IrBlock block, IrLocal list, long most) {
    var own = 0;
    var nested = 0L;
    for (var index = 0; index < block.Statements.Count; ++index)
      if (Appended(block.Statements[index]) is { } appended)
        own += appended.Local == list ? 1 : 0;
      else
        nested += block.Statements[index] switch {
          IrBlock inner => AppendsOf(inner, list, most),
          IrIf { Else: { } otherwise } choice => Math.Min(AppendsOf(choice.Then, list, most), AppendsOf(otherwise, list, most)),
          _ when Inner(block.Statements, index) is var (loop, passes) => passes * AppendsOf(loop.Body, list, most),
          _ => 0
        };

    // What stands in the pass itself is no more than the source has.
    return own + nested <= most ? (int)(own + nested) : own;
  }

  /// <summary>The loop between constants a statement of a block is, whose counter the statement in front of it declares, and its passes.</summary>
  private static (IrFor Loop, long Passes)? Inner(IReadOnlyList<IrStmt> statements, int index)
    => index > 0 && statements[index - 1] is IrDeclare { Local: var counter, Initializer: { } first } && CppCounters.LoopOf(statements[index], counter) is { } loop && Passes(counter, first, loop) is { } passes
      ? (loop, passes) : null;

  /// <summary>Whether a loop gives the variable of a list another one, or takes elements from it: what it appends is then not what the list holds.</summary>
  private static bool IsLost(IrLocal list, IrFor loop) => CppWholeNumbers.WrittenOrDeclared(loop.Body.Statements).Contains(list)
    || IrTree.Nodes(loop.Body).Any(node => node is IrCollection { Op: IrCollectionOp.ListClear or IrCollectionOp.ListRemoveAt or IrCollectionOp.ListRemoveLast, Arguments: [IrLocalRef { Local: var shortened }, ..] } && shortened == list);

  /// <summary>The variable a statement appends to, or <see langword="null"/>.</summary>
  private static IrLocalRef? Appended(IrStmt statement)
    => statement is IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [IrLocalRef list, _] } } ? list : null;

  /// <summary>Whether a variable holds a new list no statement has named since.</summary>
  private static bool IsNew(IrLocal list, IReadOnlyList<IrStmt> before)
    => Declaration(list, before) is var at and >= 0 && before[at] is IrDeclare { Initializer: IrCollection { Op: IrCollectionOp.ListNew } } && !before.Skip(at + 1).SelectMany(IrClosures.Named).Contains(list);

  /// <summary>Whether an end is not below zero and no more than a small constant or the length of what exists.</summary>
  private static bool IsKnown(IrExpr end, IReadOnlyList<IrStmt> before) => end switch {
    IrConst constant => constant.Type.IsInteger && constant.Value is >= 0 and <= Most,
    IrConstRef { Constant: { Type.IsInteger: true, Values: [var value] } } => value is >= 0 and <= Most,
    IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [var left, var right] } => IsKnown(Whole(left), before) && IsKnown(Whole(right), before),
    IrLocalRef { Local: var local } => Declaration(local, before) is var at and >= 0 && before[at] is IrDeclare { Initializer: { } made }
      && IsKnown(Whole(made), [.. before.Take(at)]) && !before.Skip(at + 1).Any(statement => CppCounters.Writes(statement, local)),
    _ => Measured(end) is { } sequence && (sequence is IrConstRef || CppAppends.IsPath(sequence))
  };

  /// <summary>Whether an end is an integer a variable or a field holds, other than the counter.</summary>
  private static bool IsGiven(IrExpr end, IrLocal counter)
    => end.Type is { IsInteger: true, IsEnum: false, Bits: <= 64 }
      && (end is IrLocalRef { Local: var local } ? local != counter : end is IrFieldLoad { Target: IrLocalRef });

  /// <summary>Whether a statement of a loop does nothing but append or declare: it cannot throw, leave the loop or write the end or the counter.</summary>
  private static bool IsCertain(IrStmt statement) => statement switch {
    IrBlock block => AreCertain(block.Statements),
    IrDeclare declare => declare.Initializer is null || IsTotal(declare.Initializer),
    IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [IrLocalRef, var value] } } => IsTotal(value),
    _ => false
  };

  /// <summary>The same of the statements of a block, where a loop between constants ends as well.</summary>
  private static bool AreCertain(IReadOnlyList<IrStmt> statements)
    => statements.Index().All(statement => IsCertain(statement.Item) || Inner(statements, statement.Index) is var (loop, _) && AreCertain(loop.Body.Statements));

  /// <summary>Whether a value is there without an effect and without an exception.</summary>
  private static bool IsTotal(IrExpr value) => value is IrNull or IrCollection { Op: IrCollectionOp.ListNew, Arguments: [] } || IrPurity.IsPure(value);

  /// <summary>The array, the view, the list or the string a length is taken of, or <see langword="null"/>.</summary>
  /// <param name="end">The length.</param>
  public static IrExpr? Measured(IrExpr end) => end switch {
    IrArrayLength length => length.Array,
    IrIntrinsic { Op: IrIntrinsicOp.ViewLength or IrIntrinsicOp.StrLength, Arguments: [var whole] } => whole,
    IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var list] } => list,
    _ => null
  };

  private static int Declaration(IrLocal local, IReadOnlyList<IrStmt> before) {
    var at = before.Count - 1;
    while (at >= 0 && !(before[at] is IrDeclare declare && declare.Local == local))
      --at;
    return at;
  }

  /// <summary>A number without the conversions that keep every length as it is.</summary>
  private static IrExpr Whole(IrExpr value)
    => value is IrConvert { Operand: var operand } && (value.Type == IrType.F64 || value.Type is { IsInteger: true, IsEnum: false, Bits: >= 32 }) ? Whole(operand) : value;

  /// <summary>An integer without the conversions to more bits or to a floating-point number.</summary>
  private static IrExpr Kept(IrExpr value)
    => value is IrConvert { Type: var type, Operand: { Type: { IsInteger: true } given } operand } && (type == IrType.F64 || (type.IsInteger && type.Bits > given.Bits)) ? Kept(operand) : value;

}
