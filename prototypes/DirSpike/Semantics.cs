using System;
using System.Collections.Concurrent;
using Polypiler.Core.IR;

namespace DirSpike;

/// <summary>
/// The meaning of an operation on constants, taken from the tree: the operation is built as a tree node over
/// constants and evaluated by <c>IrInterpreter</c> (through <c>IrPassSupport.Evaluate</c>). No arithmetic is
/// implemented twice. Results are cached, so the timed runs measure the representation, not the interpreter.
/// </summary>
public static class Semantics {

  private static readonly ConcurrentDictionary<(Op, object?, IrType, IrType, long, IrType?, long), long?> _cache = new();

  /// <summary>The value of an operation over constant operands, or <see langword="null"/> when it traps or is no integer.</summary>
  public static long? Fold(Op op, object? payload, IrType type, IrType leftType, long left, IrType? rightType, long right)
    => _cache.GetOrAdd((op, payload, type, leftType, left, rightType, right), key => Evaluate(key.Item1, key.Item2, key.Item3, key.Item4, key.Item5, key.Item6, key.Item7));

  private static long? Evaluate(Op op, object? payload, IrType type, IrType leftType, long left, IrType? rightType, long right) {
    if (!Scalar(leftType) || (rightType is not null && !Scalar(rightType)) || !Scalar(type))
      return null;
    IrExpr expression = op switch {
      Op.Binary => new IrBinary((IrBinaryOp)payload!, new IrConst(leftType, left), new IrConst(rightType!, right)),
      Op.Unary => new IrUnary((IrUnaryOp)payload!, new IrConst(leftType, left)),
      Op.Convert => new IrConvert(type, new IrConst(leftType, left), (IrConversion)payload!),
      _ => throw new InvalidOperationException(op.ToString())
    };
    var function = new IrFunction("value", true, type, [], [], new IrBlock([new IrReturn(expression)]));
    try {
      return IrInterpreter.Call(new IrModule("constant", [function]), function.Name, [], 1000) switch {
        bool truth => truth ? 1 : 0,
        ulong word => unchecked((long)word),
        var other => System.Convert.ToInt64(other, System.Globalization.CultureInfo.InvariantCulture)
      };
    } catch (IrException) {
      return null;
    }
  }

  /// <summary>Whether a type is one the prototype folds: an integer or a truth value.</summary>
  public static bool Scalar(IrType type) => type.IsInteger || type.Representation == IrType.Bool;

}
