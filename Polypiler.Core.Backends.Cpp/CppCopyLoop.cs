using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// A loop that puts every element of a container, converted to another type, into a new array of the same length:
/// <c>r = new T[a.Length]; i = 0; while (i &lt; a.Length) { r[i] = (T)a[i]; i = i + 1; }</c>.
/// </summary>
/// <param name="Copy">The new array.</param>
/// <param name="Source">The array, the list or the view it is made of.</param>
/// <param name="At">The counter.</param>
/// <param name="From">The type of the elements of the source.</param>
/// <param name="Value">What an element of the new array is given, whose last conversion is the only one that may change it.</param>
internal sealed record CppCopyLoop(IrLocal Copy, IrLocal Source, IrLocal At, IrType From, IrExpr Value) {

  /// <summary>The number of statements of such a loop: the array, the counter and the loop itself.</summary>
  public const int Length = 3;

  /// <summary>Whether C++ converts the elements alike where a range of the source makes a container of the others: a wrap or a rounding, never a trap.</summary>
  public bool IsRange => this.Value is IrConvert { Contract: IrConversion.Wrap, Type: var to } && IsNumber(to) && IsNumber(this.From) && (to.IsFloat || this.From.IsInteger);

  /// <summary>Whether the elements stay what they are.</summary>
  public bool IsSame => this.Value is not IrConvert;

  /// <summary>The loop that starts at a statement, or <see langword="null"/>.</summary>
  /// <param name="statements">The statements.</param>
  /// <param name="first">The index of the one that makes the array.</param>
  /// <param name="named">The length of a container that is in a variable when the loop starts (<see cref="LengthIn"/>).</param>
  public static CppCopyLoop? Find(IReadOnlyList<IrStmt> statements, int first, (IrLocal Length, IrLocal Source)? named = null) {
    IrLocal? MeasuredBy(IrExpr length) => named is { } known && Is(length, known.Length) ? known.Source : Measured(length);
    if (first + Length > statements.Count
        || statements[first] is not IrDeclare { Local: var copy, Initializer: IrNewArray { Length: var length } } || MeasuredBy(length) is not { } source
        || statements[first + 1] is not IrDeclare { Local: var at, Initializer: IrConst { Value: 0 } })
      return null;

    var (condition, store, step) = statements[first + 2] switch {
      IrFor { Body.Statements: [IrStore only], Step.Statements: [var next] } counted => (counted.Condition, only, next),
      IrWhile { Body.Statements: [IrStore before, var last] } open => (open.Condition, before, last),
      _ => (null, null, null)
    };
    return condition is IrBinary { Op: IrBinaryOp.Less, Left: var tested, Right: var end } && Is(tested, at) && MeasuredBy(end) == source
      && step is IrAssign { Local: var stepped, Value: IrBinary { Op: IrBinaryOp.Add, Left: var from, Right: IrConst { Value: 1 } } } && stepped == at && Is(from, at)
      && Is(store!.Array, copy) && Is(store.Index, at)
      && Widened(store.Value is IrConvert { Operand: var operand } ? operand : store.Value) is var element && Read(element) is var (container, index) && Is(container, source) && Is(index, at)
      ? new(copy, source, at, element.Type, store.Value) : null;
  }

  /// <summary>The variable a statement declares as the length of an array, a list or a view, and the variable that one is in.</summary>
  /// <param name="statement">The statement.</param>
  public static (IrLocal Length, IrLocal Source)? LengthIn(IrStmt statement) => statement is IrDeclare { Local: var length, Initializer: { } value } && Measured(value) is { } source ? (length, source) : null;

  /// <summary>The loop that is all a function does, which gives back the copy of its only parameter; <see langword="null"/> for any other function.</summary>
  /// <param name="function">The function.</param>
  public static CppCopyLoop? Whole(IrFunction function)
    => function is { IsAsync: false, Parameters: [{ IsReference: false } source], Body.Statements: { Count: Length + 1 } statements } && Find(statements, 0) is { } loop && loop.Source == source
      && statements[Length] is IrReturn { Value: { } given } && Is(given, loop.Copy) ? loop : null;

  private static bool Is(IrExpr value, IrLocal local) => value is IrLocalRef { Local: var named } && named == local;

  private static bool IsNumber(IrType type) => type.IsNumeric && !type.IsEnum;

  /// <summary>The variable whose length an expression is.</summary>
  private static IrLocal? Measured(IrExpr length) => length switch {
    IrArrayLength { Array: IrLocalRef { Local: var array } } => array,
    IrCollection { Op: IrCollectionOp.ListCount, Arguments: [IrLocalRef { Local: var list }] } => list,
    IrIntrinsic { Op: IrIntrinsicOp.ViewLength, Arguments: [IrLocalRef { Local: var view }] } => view,
    _ => null
  };

  private static (IrExpr Container, IrExpr Index)? Read(IrExpr element) => element switch {
    IrArrayLoad load => (load.Array, load.Index),
    IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, var index] } => (list, index),
    _ => null
  };

  /// <summary>An integer without the conversions to wider types that hold every value of it.</summary>
  private static IrExpr Widened(IrExpr integer) => integer is IrConvert { Operand: { Type.IsInteger: true } inner } && inner.Type.Bits < integer.Type.Bits && integer.Type.IsInteger
    && (integer.Type.IsSigned || !inner.Type.IsSigned) ? Widened(inner) : integer;

}
