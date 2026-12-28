using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

internal static partial class JvmWords {

  /// <summary>
  /// The functions of a module that shift a word by any count (#3882): by 0 to 63 bits, by -1 to -63 to the other side, as
  /// BigInt does it, and to zero by any other count. They are functions, which HotSpot writes where they are called: a
  /// choice needs a frame that names every variable of the method it stands in.
  /// </summary>
  /// <param name="names">The names that are taken.</param>
  private sealed class AnyShifts(HashSet<string> names) {

    private readonly Dictionary<IrBinaryOp, IrFunction> _functions = [];

    /// <summary>The functions that are called.</summary>
    public IEnumerable<IrFunction> Functions => this._functions.Values;

    /// <summary>The call that shifts a word.</summary>
    /// <param name="op">To the left or to the right.</param>
    /// <param name="word">The word.</param>
    /// <param name="count">The count.</param>
    public IrCall Of(IrBinaryOp op, IrExpr word, IrExpr count) {
      if (!this._functions.TryGetValue(op, out var function))
        this._functions[op] = function = this.Made(op);
      return new(function.Name, IrType.U64, [word, count]);
    }

    private IrFunction Made(IrBinaryOp op) {
      var isLeft = op == IrBinaryOp.ShiftLeft;
      var name = isLeft ? "$shiftLeft" : "$shiftRight";
      while (!names.Add(name))
        name += "$";
      var (word, count) = (new IrLocal("word", IrType.U64), new IrLocal("count", IrType.I32));
      IrStmt Within(IrBinaryOp test, int limit, IrBinaryOp shift, IrExpr by) => new IrIf(new IrBinary(test, new IrLocalRef(count), new IrConst(IrType.I32, limit)), new([new IrReturn(new IrBinary(shift, new IrLocalRef(word), by))]), null);
      return new(name, false, IrType.U64, [word, count], [], new([
        new IrIf(new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(count), new IrConst(IrType.I32, 0)), new([
          Within(IrBinaryOp.Less, 64, op, new IrLocalRef(count)),
          new IrReturn(new IrConst(IrType.U64, 0))
        ]), null),
        Within(IrBinaryOp.Greater, -64, isLeft ? IrBinaryOp.ShiftRight : IrBinaryOp.ShiftLeft, new IrUnary(IrUnaryOp.Negate, new IrLocalRef(count))),
        new IrReturn(new IrConst(IrType.U64, 0))
      ]));
    }

  }

  private sealed partial class Rewriter {

    private AnyShifts _shifts = new([]);

    /// <summary>
    /// Whether the low 64 bits of a number shifted by a count that nothing bounds are made of its own low 64 bits (#3882):
    /// those of a word are, and to the left those of any number, if the count is not negative.
    /// </summary>
    private bool IsLowByAnyCount(IrBinary shift) => this.IsWord(shift.Left) || shift.Op == IrBinaryOp.ShiftLeft && this.Range(shift.Right).Low >= 0;

  }

}
