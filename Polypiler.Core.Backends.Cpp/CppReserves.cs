using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>A new list a counted loop appends to (#3604).</summary>
/// <param name="List">The list, as the first append names it.</param>
/// <param name="End">The end of the counter, which starts at 0: an integer constant, a length, the smaller of two, a variable, or a given number and zero, whichever is greater.</param>
/// <param name="Step">What the counter is raised by after every pass.</param>
/// <param name="Appends">The number of appends in a pass.</param>
internal sealed record CppReserve(IrLocalRef List, IrExpr End, long Step, int Appends);

/// <summary>
/// The lists a <c>reserve</c> in front of a loop saves from growing pass by pass (#3604). It changes nothing the
/// program sees, but asks for all of the memory at once: a number the program is only given may be far above
/// what the loop appends before it throws, so the end is one that something of that length exists for, or a
/// small constant. A given number is one only where no pass can do anything but append (#3750).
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
    if (!counter.Type.IsInteger || first is not IrConst { Value: 0 }
      || CppCounters.StepOf(loop.Step.Statements[0]) is not { IsUp: true, Amount.Value: > 0 and <= Most and var step }
      || loop.Condition is not IrBinary { Op: IrBinaryOp.Less, Left: var compared, Right: var bound } || Whole(compared) is not IrLocalRef { Local: var tested } || tested != counter
      || IrBodies.Statements(loop.Body).Any(statement => statement is IrBreak or IrContinue or IrReturn))
      return [];

    var end = Whole(bound);
    if (!IsKnown(end, before)) {
      end = Kept(bound);
      if (!IsGiven(end, counter) || !loop.Body.Statements.All(IsCertain))
        return [];

      // A number below zero is no pass; as a size it would be a very great one.
      if (end.Type.IsSigned)
        end = new IrIntrinsic(IrIntrinsicOp.Max, end.Type, [end, new IrConst(end.Type, 0)]);
    }

    return loop.Body.Statements.Select(Appended).OfType<IrLocalRef>().GroupBy(list => list.Local)
      .Where(appends => IsNew(appends.Key, before) && !IrTree.Nodes(end).Any(node => node is IrLocalRef { Local: var named } && named == appends.Key))
      .Select(appends => new CppReserve(appends.First(), end, step, appends.Count()));
  }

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
    IrDeclare declare => declare.Initializer is null || IsTotal(declare.Initializer),
    IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [IrLocalRef, var value] } } => IsTotal(value),
    _ => false
  };

  /// <summary>Whether a value is there without an effect and without an exception.</summary>
  private static bool IsTotal(IrExpr value) => value is IrNull or IrCollection { Op: IrCollectionOp.ListNew } || IrPurity.IsPure(value);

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

  /// <summary>A number without the conversions that keep every value of it.</summary>
  private static IrExpr Kept(IrExpr value)
    => value is IrConvert { Operand: { Type: { IsInteger: true } given } operand } && (value.Type == IrType.F64 || (value.Type is { IsInteger: true, IsEnum: false } type && (type.Bits > given.Bits || (type.Bits == given.Bits && type.IsSigned == given.IsSigned)))) ? Kept(operand) : value;

}
