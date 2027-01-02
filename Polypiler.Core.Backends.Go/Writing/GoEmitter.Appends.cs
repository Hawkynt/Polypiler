using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Loops that append every element of an array, a view or a list, one a pass (#3103, #4486).
  private sealed partial class Writer {

    /// <summary>
    /// A loop from 0 up to the length of an array, a view or a list whose passes append its element and do nothing
    /// else, as the one append it is: <c>*l = append(*l, a...)</c>. Where the list, or an object it is read
    /// from, may be <c>nil</c>, the append stands behind <c>if len(a) > 0</c>: a loop without passes never
    /// touches it. It has a pass where the statement in front has left without one (#3927). A list appended to itself has no end in the source; here it is doubled.
    /// </summary>
    /// <param name="counter">The counter, which nothing but the loop reads.</param>
    /// <param name="first">The value the counter starts with.</param>
    /// <param name="condition">The condition of the loop.</param>
    /// <param name="body">The statements of a pass, without the step.</param>
    /// <param name="step">The step.</param>
    /// <returns>The statement, or <see langword="null"/> for any other loop.</returns>
    private GoStmt? AppendAll(IrLocal counter, IrExpr first, IrExpr condition, IReadOnlyList<IrStmt> body, IrStmt step) {
      if (first is not IrConst { Value: 0 } || Limit(counter, condition, step) is not { } limit)
        return null;

      return Counted(limit) is { } source && IsPath(source) && Appended(body) is var (target, value) && Element(value) is var (from, index) && from == source
        && IsCounter(index, counter)
        ? this.AppendAll(target, source)
        : null;
    }

    /// <summary>The same of a loop over a list that sees the elements added to it: <c>for (const x of a) l.push(x)</c>.</summary>
    private GoStmt? AppendAll(IrForEachCollection loop)
      => loop.Mode != EnumerationMode.Checked && !this.AreWatched(loop.Body.Statements) && IsPath(loop.Collection) && Appended(loop.Body.Statements) is (var target, IrLocalRef { Local: var value }) && value == loop.Element
        ? this.AppendAll(target, loop.Collection)
        : null;

    private GoStmt? AppendAll(IrExpr target, IrExpr source) {
      if (target.Type.Element != this.ElementOf(source) || target == source)
        return null;

      var (list, array) = (this.Expression(target), this.Expression(source));
      var items = source.Type.IsList ? Items(array) : array;
      // The length of a null array traps, and that of nil is 0.
      var measured = source.Type.IsList ? items : this.Measured(source, array);
      if (this.IsMade(target))
        return Become(list, Append(Items(list), measured, true));

      if (this._ahead is IrIf { Else: null, Then.Statements: [.., IrReturn or IrThrow], Condition: var left } && IsEmpty(left, source))
        return Become(list, Append(Items(list), items, true));

      return new GoIf(null, new GoBinary(Call(Name("len"), measured), ">", new GoInt(0)), new GoBlock([Become(list, Append(Items(list), items, true))]), null);
    }

    /// <summary>Whether a condition holds wherever an array, a view or a list has no element.</summary>
    private static bool IsEmpty(IrExpr condition, IrExpr source) => condition switch {
      IrBinary { Op: IrBinaryOp.LogicalOr } either => IsEmpty(either.Left, source) || IsEmpty(either.Right, source),
      IrBinary { Op: IrBinaryOp.Equal, Left: var length, Right: IrConst { Value: 0 } } => Counted(length) == source,
      _ => false
    };

    /// <summary>The list a body appends one value to, and the value; a temporary the append alone reads stands for what it was made from.</summary>
    private static (IrExpr List, IrExpr Value)? Appended(IReadOnlyList<IrStmt> body) {
      if (body.Count == 0 || GoPrivateLists.Appended(body[^1]) is not var (list, value))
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

    /// <summary>The array, view or list an expression reads an element of, and the index.</summary>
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
      IrLocalRef { Local: var local } => this._made.Contains(local) || this._slices.Contains(local),
      IrFieldLoad { Target: IrLocalRef { Local: var holder }, Field: var field } => holder == this._receiver && this._nulls.HoldsMadeLists(field),
      _ => false
    };

    /// <summary>
    /// How many statements from an index on are appends to one variable that can be one append (#3107): the
    /// values behind the first are evaluated before it is in the list, and where one panics none is. Nobody
    /// sees that of a private list, nor of values that neither call, read an element nor panic.
    /// </summary>
    private int Joined(IReadOnlyList<IrStmt> statements, int index) {
      if (GoPrivateLists.Appended(statements[index]) is not { List: IrLocalRef { Local: var list } first })
        return 1;

      var end = index + 1;
      while (end < statements.Count && GoPrivateLists.Appended(statements[end]) is var (next, value) && next == first
        && (IsPlain(value) || (this._private.Contains(statements[end]) && !IrTree.Nodes(value).Any(node => node is IrLocalRef { Local: var read } && read == list))))
        ++end;

      return end - index;
    }

    /// <summary>Appends of several values to one list: <c>*l = append(*l, a, b)</c>.</summary>
    private void AppendJoined(IReadOnlyList<IrStmt> appends, List<GoStmt> output) {
      var saved = this._prelude;
      this._prelude = [];
      var values = appends.Select(append => GoPrivateLists.Appended(append)!.Value).ToList();
      var list = values[0].List;
      // The first value may call what changes a list others hold as well.
      var operands = this._private.Contains(appends[0])
        ? this.Operands([list, .. values.Select(pair => this.As(pair.Value, list.Type.Element!))])
        : this.ListOperands([list, .. values.Select(pair => pair.Value)]);
      output.AddRange(this._prelude);
      output.Add(Become(operands[0], new GoCall(Name("append"), [Items(operands[0]), .. operands[1..]])));
      output.AddRange(this.Told((IrCollection)((IrExprStmt)appends[0]).Expression));
      this._prelude = saved;
    }

    /// <summary>Whether evaluating an expression neither calls, reads what a list holds, nor panics: constants, variables, and arithmetic that wraps on them.</summary>
    private static bool IsPlain(IrExpr value) => value switch {
      IrConst or IrStrConst or IrNull or IrLocalRef => true,
      IrConvert { Contract: not IrConversion.Trap, Type.IsNumeric: true, Operand: { Type.IsNumeric: true } operand } => IsPlain(operand),
      IrBinary { Left.Type.IsNumeric: true } binary => !(IrOperators.Traps(binary.Op) || (binary.Op is IrBinaryOp.Divide or IrBinaryOp.Remainder && binary.Type.IsInteger)) && IsPlain(binary.Left) && IsPlain(binary.Right),
      _ => false
    };

  }

}
