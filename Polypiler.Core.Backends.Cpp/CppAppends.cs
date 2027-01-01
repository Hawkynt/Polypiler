using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>A loop that appends consecutive elements of an array or a list to a list, and does nothing else (#3435).</summary>
/// <param name="List">The list appended to.</param>
/// <param name="Source">What the elements are read from.</param>
/// <param name="From">The index of the first element; <see langword="null"/> where every element is appended.</param>
/// <param name="End">The index behind the last one.</param>
internal sealed record CppAppend(IrExpr List, IrExpr Source, IrExpr? From, IrExpr End);

/// <summary>
/// The loops that are one <c>insert</c> of the standard library (#3435). The passes read the same list and the
/// same source, since an append changes no variable; a view is left out where it may show the list itself; whether both are one at run time is for the caller to ask.
/// </summary>
internal static class CppAppends {

  /// <summary>The append a loop is, or <see langword="null"/>. Nothing after the loop names its counter.</summary>
  /// <param name="counter">The counter.</param>
  /// <param name="first">The value the counter starts with, which may be evaluated twice.</param>
  /// <param name="loop">The loop.</param>
  /// <param name="isApart">Whether a view shows no element of a list the loop writes; <see langword="null"/> where nobody knows.</param>
  public static CppAppend? Of(IrLocal counter, IrExpr first, IrFor loop, Func<IrExpr, bool>? isApart = null) {
    if (CppCounters.StepOf(loop.Step.Statements[0]) is not { IsByOne: true, IsUp: true }
      || loop.Condition is not IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var compared }, Right: var bound } || compared != counter
      || Appended(loop.Body.Statements) is not var (list, value) || ElementOf(Unwidened(value)) is not var (source, index)
      || Whole(index) is not IrLocalRef { Local: var at } || at != counter
      || !IsPath(list) || !IsPath(source) || (source.Type.IsView && isApart?.Invoke(source) != true) || list == source || value.Type != list.Type.Element || !IsValue(source.Type.Element!))
      return null;

    var end = Whole(bound);
    if (first is IrConst { Value: 0 } && Measured(end) == source)
      return new(list, source, null, end);

    // A part of a view would be cut out of it once more.
    if (source.Type.IsView)
      return null;

    var isEnd = end is IrConst || (end is IrLocalRef { Local: var last } && last != counter) || Measured(end) == source;
    return counter.Type == IrType.I32 && isEnd ? new(list, source, first, end) : null;
  }

  /// <summary>The list a pass appends one value to, and the value; a temporary stands for what it was made from.</summary>
  private static (IrExpr List, IrExpr Value)? Appended(IReadOnlyList<IrStmt> pass) {
    if (pass is not [.., IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [var list, var value] } }])
      return null;

    foreach (var statement in pass.SkipLast(1).Reverse())
      if (statement is not IrDeclare { Local: var local, Initializer: { } made })
        return null;
      else if (list is IrLocalRef { Local: var holder } && holder == local)
        list = made;
      else if (value is IrLocalRef { Local: var element } && element == local)
        value = made;
      else
        return null;

    return (list, value);
  }

  private static (IrExpr Source, IrExpr Index)? ElementOf(IrExpr value) => value switch {
    IrArrayLoad load => (load.Array, load.Index),
    IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, var index] } => (list, index),
    _ => null
  };

  /// <summary>
  /// An element without the conversion to the type of the list, where that type has every number of its own (#4351), so that
  /// <c>insert</c> converts it to the same.
  /// </summary>
  private static IrExpr Unwidened(IrExpr value)
    => value is IrConvert { Operand: { Type: { IsInteger: true, IsEnum: false } narrow } operand, Type: { IsEnum: false } wide }
      && (wide == IrType.F64 ? narrow.Bits <= 32 : wide.IsInteger && narrow.Bits < wide.Bits && (wide.IsSigned || !narrow.IsSigned)) ? operand : value;

  /// <summary>The array or the list a length is taken of, or <see langword="null"/>.</summary>
  private static IrExpr? Measured(IrExpr end) => end switch {
    IrArrayLength length => length.Array,
    IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var list] } => list,
    IrIntrinsic { Op: IrIntrinsicOp.ViewLength, Arguments: [var view] } => view,
    _ => null
  };

  /// <summary>A number without the conversions between <c>i32</c> and <c>f64</c>, which keep a counter and a length as they are.</summary>
  private static IrExpr Whole(IrExpr value)
    => value is IrConvert { Operand: var operand } && IsCount(value.Type) && IsCount(operand.Type) ? Whole(operand) : value;

  private static bool IsCount(IrType type) => type == IrType.I32 || type == IrType.F64;

  /// <summary>Whether an expression is a variable, a global or a field of one: no append gives it another value.</summary>
  /// <param name="expression">The expression.</param>
  public static bool IsPath(IrExpr expression) => expression switch {
    IrLocalRef or IrGlobalRef => true,
    IrFieldLoad load => IsPath(load.Target),
    _ => false
  };

  /// <summary>Whether an element is a value: a copy of it is the element.</summary>
  private static bool IsValue(IrType type) => type.IsNumeric || type == IrType.Bool || type.IsBigInt || type.IsString;

}
