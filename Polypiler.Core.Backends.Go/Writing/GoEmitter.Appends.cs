using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Loops that append every element of an array or a list, one a pass (#3103).
  private sealed partial class Writer {

    /// <summary>
    /// A loop from 0 up to the length of an array or a list whose passes append its element and do nothing
    /// else, as the one append it is: <c>*l = append(*l, a...)</c>. Where the list, or an object it is read
    /// from, may be <c>nil</c>, the append stands behind <c>if len(a) > 0</c>: a loop without passes never
    /// touches it. A list appended to itself has no end in the source; here it is doubled.
    /// </summary>
    /// <param name="counter">The counter, which nothing but the loop reads.</param>
    /// <param name="first">The value the counter starts with.</param>
    /// <param name="condition">The condition of the loop.</param>
    /// <param name="body">The statements of a pass, without the step.</param>
    /// <param name="step">The step.</param>
    /// <returns>The statement, or <see langword="null"/> for any other loop.</returns>
    private GoStmt? AppendAll(IrLocal counter, IrExpr first, IrExpr condition, IReadOnlyList<IrStmt> body, IrStmt step) {
      if (first is not IrConst { Value: 0 } || !IsNext(step, counter) || condition is not IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var tested } } test || tested != counter)
        return null;

      var source = Whole(test.Right) switch {
        IrArrayLength { Array: var array } when IsSlice(array.Type) => array,
        IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var list] } => list,
        _ => null
      };
      return source is not null && IsPath(source) && Appended(body) is var (target, value) && Element(value) is var (from, index) && from == source
        && Whole(index) is IrLocalRef { Local: var read } && read == counter
        ? this.AppendAll(target, source)
        : null;
    }

    /// <summary>The same of a loop over a list that sees the elements added to it: <c>for (const x of a) l.push(x)</c>.</summary>
    private GoStmt? AppendAll(IrForEachCollection loop)
      => loop.Mode != EnumerationMode.Checked && IsPath(loop.Collection) && Appended(loop.Body.Statements) is (var target, IrLocalRef { Local: var value }) && value == loop.Element
        ? this.AppendAll(target, loop.Collection)
        : null;

    private GoStmt? AppendAll(IrExpr target, IrExpr source) {
      if (target.Type.Element != source.Type.Element || target == source)
        return null;

      var (list, array) = (this.Expression(target), this.Expression(source));
      var items = source.Type.IsList ? Items(array) : array;
      // The length of a null array traps, and that of nil is 0.
      var measured = source.Type.IsList ? items : this.Measured(source, array);
      if (this.IsMade(target))
        return Become(list, Append(Items(list), measured, true));

      return new GoIf(null, new GoBinary(Call(Name("len"), measured), ">", new GoInt(0)), new GoBlock([Become(list, Append(Items(list), items, true))]), null);
    }

    /// <summary>The list a body appends one value to, and the value; a temporary the append alone reads stands for what it was made from.</summary>
    private static (IrExpr List, IrExpr Value)? Appended(IReadOnlyList<IrStmt> body) {
      if (body is not [.., IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [var list, var value] } }])
        return null;

      for (var index = body.Count - 2; index >= 0; --index) {
        if (body[index] is not IrDeclare { Local: var local, Initializer: { } made })
          return null;

        if (list is IrLocalRef { Local: var holder } && holder == local)
          list = made;
        else if (value is IrLocalRef { Local: var element } && element == local)
          value = made;
        else
          return null;
      }

      return IsPath(list) ? (list, value) : null;
    }

    /// <summary>The array or list an expression reads an element of, and the index.</summary>
    private static (IrExpr From, IrExpr Index)? Element(IrExpr value) => value switch {
      IrArrayLoad load => (load.Array, load.Index),
      IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, var index] } => (list, index),
      _ => null
    };

    /// <summary>A whole number no longer than a list, without the conversions between <c>i32</c> and <c>f64</c>, which keep its value.</summary>
    private static IrExpr Whole(IrExpr value) => value is IrConvert { Operand: var operand } && IsCount(value.Type) && IsCount(operand.Type) ? Whole(operand) : value;

    private static bool IsCount(IrType type) => type == IrType.I32 || type == IrType.F64;

    /// <summary>Whether a statement adds one to a counter.</summary>
    private static bool IsNext(IrStmt step, IrLocal counter) => IsCount(counter.Type) && step switch {
      IrExprStmt { Expression: IrStep { Increment: true } } => Steps(step, counter),
      IrAssign { Value: IrBinary { Op: IrBinaryOp.Add, Left: IrLocalRef { Local: var read }, Right: IrConst one } } assignment
        => assignment.Local == counter && read == counter && one.Value == (counter.Type.IsFloat ? IrOperators.Bits(IrType.F64, 1) : 1),
      _ => false
    };

    /// <summary>Whether an expression is a variable, a global, or a field of one, or of a field of one: an append changes none of them.</summary>
    private static bool IsPath(IrExpr expression) => expression is IrLocalRef or IrGlobalRef || (expression is IrFieldLoad load && IsPath(load.Target));

    /// <summary>Whether a list is there whatever happened before: a variable that only ever holds lists made for it, or such a field of the object of the method.</summary>
    private bool IsMade(IrExpr list) => list switch {
      IrLocalRef { Local: var local } => this._made.Contains(local),
      IrFieldLoad { Target: IrLocalRef { Local: var holder }, Field: var field } => holder == this._receiver && this._nulls.HoldsMadeLists(field),
      _ => false
    };

  }

}
