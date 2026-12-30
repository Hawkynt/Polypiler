using System;
using System.Linq;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0030 for a remainder of doubles that only hold whole numbers (#4168): as one of integers it is the same
/// number, but for three cases its callers answer for. By 0 it is NaN, where Go's operator panics; one of a negative
/// dividend may be <c>-0</c>, which no integer is; and the IR traps where the least integer is divided by -1.
/// </summary>
internal static class GoIntegerRemainders {

  /// <summary>The bound no value reaches: from here on a double skips integers.</summary>
  private static readonly Int128 _limit = (Int128)1 << 53;

  /// <summary>The numbers a tree gives, and whether an <c>i32</c> holds them and every partial result.</summary>
  private readonly record struct Whole(ValueRange Range, bool IsNarrow) {

    public static Whole? Of(ValueRange range, bool isNarrow) => range.Min > -_limit && range.Max < _limit ? new(range, isNarrow && range.Min >= int.MinValue && range.Max <= int.MaxValue) : null;

  }

  /// <summary>
  /// The remainder of integers a remainder of doubles is where its divisor is not 0; <see langword="null"/> for any other
  /// expression, for one whose operands need not be whole numbers a double holds, by a constant below 1, and of constants alone.
  /// </summary>
  /// <param name="expression">The expression.</param>
  /// <returns>The remainder, of 32 bits where they hold every partial result, else of 64.</returns>
  public static IrBinary? Of(IrExpr expression) {
    if (expression is not IrBinary { Op: IrBinaryOp.Remainder, Type.Kind: IrTypeKind.F64 } remainder || Read(remainder.Left) is not { } dividend || Read(remainder.Right) is not { } divisor
        || (IsConstant(remainder.Right) && (Number(remainder.Right) is null or < 1 || IsConstant(remainder.Left))))
      return null;

    var type = dividend.IsNarrow && divisor.IsNarrow ? IrType.I32 : IrType.I64;
    return new IrBinary(IrBinaryOp.Remainder, Written(remainder.Left, type), Written(remainder.Right, type)) { Origins = remainder.Origins };
  }

  /// <summary>Whether an expression may be a remainder <see cref="Of"/> takes, or be made of one.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns>Whether it is a remainder of doubles.</returns>
  public static bool IsCandidate(IrExpr expression) => expression is IrBinary { Op: IrBinaryOp.Remainder, Type.Kind: IrTypeKind.F64 };

  private static bool IsConstant(IrExpr expression) => IrTree.Nodes(expression).All(node => node is IrConst or IrConstRef or IrConvert or IrBinary);

  /// <summary>The whole number a constant is, widened or not.</summary>
  private static long? Number(IrExpr expression) => expression switch {
    IrConst { Type.Kind: IrTypeKind.F64 } constant when BitConverter.Int64BitsToDouble(constant.Value) is > int.MinValue and <= int.MaxValue and var value && Math.Truncate(value) == value => (long)value,
    IrConvert { Type.Kind: IrTypeKind.F64, Operand: IrConst { Type: { IsInteger: true, Bits: <= 32 }, Value: var value } } => value,
    IrConvert { Type.Kind: IrTypeKind.F64, Operand: IrConstRef { Type: { IsInteger: true, Bits: <= 32 }, Constant.Values: [var value] } } => value,
    _ => null
  };

  private static bool IsLength(IrExpr expression)
    => expression is IrArrayLength or IrIntrinsic { Op: IrIntrinsicOp.StrLength or IrIntrinsicOp.ViewLength } or IrCollection { Op: IrCollectionOp.ListCount };

  private static Whole? Read(IrExpr expression) => expression switch {
    _ when Number(expression) is { } value => Whole.Of(new(value, value), true),
    IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type: { IsInteger: true, IsBigInt: false, Bits: <= 32 } } operand } => Whole.Of(IsLength(operand) ? new(0, int.MaxValue) : ValueRange.Of(operand.Type), true),
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply, Type.Kind: IrTypeKind.F64 } binary when Read(binary.Left) is { } left && Read(binary.Right) is { } right => Whole.Of(Made(binary.Op, left.Range, right.Range), left.IsNarrow && right.IsNarrow),
    // By a number above 0 there is no NaN inside the tree.
    IrBinary { Op: IrBinaryOp.Remainder, Type.Kind: IrTypeKind.F64 } inner when Read(inner.Left) is { } dividend && Number(inner.Right) is { } by and > 0
      => new Whole(new(dividend.Range.Min >= 0 ? 0 : 1 - by, dividend.Range.Max <= 0 ? 0 : by - 1), dividend.IsNarrow),
    _ => null
  };

  private static ValueRange Made(IrBinaryOp op, ValueRange left, ValueRange right) {
    if (op == IrBinaryOp.Add)
      return new(left.Min + right.Min, left.Max + right.Max);
    if (op == IrBinaryOp.Subtract)
      return new(left.Min - right.Max, left.Max - right.Min);

    Int128[] corners = [left.Min * right.Min, left.Min * right.Max, left.Max * right.Min, left.Max * right.Max];
    return new(corners.Min(), corners.Max());
  }

  private static IrExpr Written(IrExpr expression, IrType type) {
    if (expression is IrConst or IrConvert { Operand: IrConst })
      return new IrConst(type, Number(expression)!.Value);
    if (expression is IrConvert conversion)
      return conversion.Operand.Type == type ? conversion.Operand : new IrConvert(type, conversion.Operand);

    var binary = (IrBinary)expression;
    return new IrBinary(binary.Op, Written(binary.Left, type), Written(binary.Right, type)) { Origins = binary.Origins };
  }

}
