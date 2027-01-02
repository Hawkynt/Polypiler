using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// A write to a list that appends where the index is the length, as JavaScript means <c>list[index] = value</c> (#4833): the
/// statement the frontend gives for it, which one call says.
/// </summary>
/// <param name="List">The list as the test names it, which is where it is evaluated first.</param>
/// <param name="Index">The index.</param>
/// <param name="Append">The append, whose value is the one of the assignment too.</param>
internal sealed record CppPut(IrExpr List, IrExpr Index, IrCollection Append) {

  /// <summary>
  /// The write a statement is, or <see langword="null"/>. C++ evaluates the arguments of a call in any order, and each of them
  /// once: the list and the index are only read, as <see cref="CppCompound.IsSame"/> asks, and the value is there already.
  /// </summary>
  /// <param name="statement">The statement.</param>
  public static CppPut? Of(IrIf statement) => statement is {
    Condition: IrBinary { Op: IrBinaryOp.Equal, Left: var index, Right: IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var list] } },
    Then.Statements: [IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [var grown, var added] } append }],
    Else.Statements: [IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListSet, Arguments: [var written, var at, var value] } }]
  } && value == added && IsThere(value) && CppCompound.IsSame(list, grown) && CppCompound.IsSame(list, written) && CppCompound.IsSame(index, at) ? new(list, index, append) : null;

  /// <summary>Whether a value is there already, or a conversion of one that never throws.</summary>
  private static bool IsThere(IrExpr value) => value is IrLocalRef or IrConst or IrConstRef or IrStrConst or IrNull or IrNone
    || (value is IrConvert { Contract: not IrConversion.Trap, Operand: var converted } && IsThere(converted));

}
