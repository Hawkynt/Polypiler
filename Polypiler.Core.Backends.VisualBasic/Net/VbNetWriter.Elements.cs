using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

internal sealed partial class VbNetWriter {

  /// <summary>A loop over the elements of an array, which <c>For Each</c> can write (#3551).</summary>
  /// <param name="Position">Where it stands in the block that declares its index.</param>
  /// <param name="Element">The variable that has the element of a pass.</param>
  /// <param name="Array">The array: a variable or a table.</param>
  /// <param name="Body">The statements of a pass, without the read of the element and the step.</param>
  private sealed record ElementLoop(int Position, IrLocal Element, IrExpr Array, IrBlock Body);

  /// <summary>
  /// The loop over the elements of an array whose index a statement of a block declares, or
  /// <see langword="null"/>. <c>For Each</c> evaluates the array once and reads each element when its pass
  /// begins, so the variable of the array must not change, and nothing else may name the index. A view is
  /// none of these: the segment of no array throws where the view is empty.
  /// </summary>
  private ElementLoop? ElementsAt(IReadOnlyList<IrStmt> statements, int index) {
    if (statements[index] is not IrDeclare { Initializer: IrConst { Value: 0 }, Local: { Type.IsInteger: true } counter } || this._captured.Contains(counter))
      return null;
    if (LoopAfter(statements, index) is not { } position || Walked(statements[position], counter) is not var (condition, element, body))
      return null;
    if (condition is not IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var tested }, Right: var bound } || tested != counter)
      return null;

    // The bound may be the length as a wider integer, which the index has the type of then.
    var length = Unwidened(bound) as IrArrayLength;
    var read = Unwidened(element.Initializer!) as IrArrayLoad;
    if (length is null || read is null || read.Array != length.Array || Unwidened(read.Index) is not IrLocalRef { Local: var place } || place != counter)
      return null;

    var isNamedElsewhere = body.Statements.Concat(statements.Skip(position + 1)).Any(other => IrClosures.Named(other).Contains(counter));
    return isNamedElsewhere || !this.IsSteady(length, IrBodies.Writes(body).Keys) ? null : new(position, element.Local, length.Array, body);
  }

  /// <summary>
  /// The condition of a loop that starts with the declaration of a variable and adds one to its index, that
  /// declaration and what is left of the body. The step is at the end of a pass or right after the declaration.
  /// </summary>
  private static (IrExpr Condition, IrDeclare Element, IrBlock Body)? Walked(IrStmt loop, IrLocal counter) {
    if (loop is IrWhile { Body.Statements: [IrDeclare { Initializer: not null } first, var early, ..] } live && StepOf(early, counter) == 1)
      return (live.Condition, first, new IrBlock([.. live.Body.Statements.Skip(2)]));

    return Parts(loop) is var (condition, body, step) && StepOf(step, counter) == 1 && body.Statements is [IrDeclare { Initializer: not null } element, ..]
      ? (condition, element, new IrBlock([.. body.Statements.Skip(1)]))
      : null;
  }

  /// <summary>
  /// Where the loop stands that a declaration belongs to: right after it, or after further declarations that
  /// do not name its variable, such as that of the bound in JavaScript's <c>for (let i = 0, n = a.length; …)</c>.
  /// </summary>
  private static int? LoopAfter(IReadOnlyList<IrStmt> statements, int index) {
    var declared = (IrDeclare)statements[index];
    var position = index + 1;
    while (declared.Initializer is IrConst && position < statements.Count && statements[position] is IrDeclare between && between.Local != declared.Local && !IrClosures.Named(between).Contains(declared.Local))
      ++position;
    return position == statements.Count ? null : position;
  }

  /// <summary>An integer without the conversions that only give it a wider type, which Visual Basic does by itself.</summary>
  private static IrExpr Unwidened(IrExpr value) {
    while (value is IrConvert { Type.IsInteger: true, Operand: { Type.IsInteger: true } operand } && IrOperators.Contains(value.Type, operand.Type))
      value = operand;
    return value;
  }

  /// <summary>
  /// The operands of a comparison: two integers widened from one type as they are, and one widened to the
  /// type of the other as it is. Those of two narrow types stay, as Visual Basic picks a type for them, and
  /// so do those of any other operation, whose type they are.
  /// </summary>
  private static (IrExpr Left, IrExpr Right) Compared(IrBinary comparison) {
    if (comparison.Op is not (IrBinaryOp.Equal or IrBinaryOp.NotEqual or IrBinaryOp.Less or IrBinaryOp.LessOrEqual or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual))
      return (comparison.Left, comparison.Right);

    var (left, right) = (Unwidened(comparison.Left), Unwidened(comparison.Right));
    return left.Type.Kind == right.Type.Kind || left == comparison.Left || right == comparison.Right ? (left, right) : (comparison.Left, comparison.Right);
  }

}
