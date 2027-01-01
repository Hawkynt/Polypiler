using System;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// What sums, differences and products of 64 bits can be (#3480). C++ leaves the overflow of a signed
/// integer undefined, so its operators stand only where the types of the operands show that every partial
/// result fits.
/// </summary>
internal static class CppWideRanges {

  /// <summary>Whether an operation is a sum, a difference or a product of <c>i64</c> that cannot overflow, nor any part of it.</summary>
  /// <param name="value">The expression.</param>
  public static bool Fits(IrExpr value) => value is IrBinary && RangeOf(value) is not null;

  /// <summary>The value of at most 32 bits an <c>i64</c> is made of, or <see langword="null"/>.</summary>
  /// <param name="value">The expression.</param>
  public static IrExpr? Leaf(IrExpr value)
    => value is IrConvert { Type.Kind: IrTypeKind.I64, Operand: { Type: { IsEnum: false, IsInteger: true, Bits: <= 32 } } operand } ? operand : null;

  /// <summary>
  /// An operation that <see cref="Fits"/> on the low 32 bits of its operands, which are all <c>u32</c> or
  /// constants a <c>u32</c> holds; <see langword="null"/> where one is anything else.
  /// </summary>
  /// <param name="value">The expression.</param>
  public static IrBinary? Low(IrExpr value) => value is IrBinary && Fits(value) ? (IrBinary?)Cut(value) : null;

  /// <summary>
  /// The answer of a comparison of two integers their types decide, <c>b &gt; 255</c> of a byte, <c>n &lt; 0</c> of a
  /// <c>u32</c> (#4267), or of an integer with itself, <c>i == i</c> (#3492): g++ warns of one written;
  /// <see langword="null"/> where it depends on the values.
  /// </summary>
  /// <param name="comparison">The comparison.</param>
  public static bool? Answer(IrBinary comparison) {
    if (comparison.Op is >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual && comparison.Left.Type.IsInteger && comparison.Left == comparison.Right && IrPurity.IsPure(comparison.Left))
      return comparison.Op is IrBinaryOp.Equal or IrBinaryOp.LessOrEqual or IrBinaryOp.GreaterOrEqual;
    if (!comparison.Left.Type.IsInteger || !comparison.Right.Type.IsInteger)
      return null;

    var (a, b) = Known(comparison.Left);
    var (c, d) = Known(comparison.Right);
    return comparison.Op switch {
      IrBinaryOp.Less => Is(b < c, a >= d),
      IrBinaryOp.LessOrEqual => Is(b <= c, a > d),
      IrBinaryOp.Greater => Is(a > d, b <= c),
      IrBinaryOp.GreaterOrEqual => Is(a >= d, b < c),
      IrBinaryOp.Equal => Is(false, b < c || a > d),
      IrBinaryOp.NotEqual => Is(b < c || a > d, false),
      _ => null
    };
  }

  /// <summary>The numbers an integer can be by its type, and by that of the narrower one it was widened from.</summary>
  private static (Int128 Least, Int128 Most) Known(IrExpr value) {
    if (RangeOf(value) is { } wide)
      return wide;
    if (value is IrConst constant)
      return (ValueOf(constant), ValueOf(constant));

    var all = Range(value.Type);
    return value is IrConvert { Operand: { Type.IsInteger: true } operand } && Known(operand) is var known && known.Least >= all.Least && known.Most <= all.Most ? known : all;
  }

  private static bool? Is(bool always, bool never) => always ? true : never ? false : null;

  /// <summary>Whether two <c>i64</c> with no <see cref="Answer"/> compare as the values of at most 32 bits they are made of, and those.</summary>
  /// <param name="comparison">The comparison.</param>
  public static (IrExpr Left, IrExpr Right)? Narrow(IrBinary comparison) => (Leaf(comparison.Left), Leaf(comparison.Right)) switch {
    ( { } left, { } right) => Promoted(left.Type) == Promoted(right.Type) ? (left, right) : null,
    ( { } left, null) when comparison.Right is IrConst constant => (left, new IrConst(Promoted(left.Type), constant.Value)),
    (null, { } right) when comparison.Left is IrConst constant => (new IrConst(Promoted(right.Type), constant.Value), right),
    _ => null
  };

  /// <summary>The type C++ computes a value of at most 32 bits in.</summary>
  private static IrType Promoted(IrType type) => type.Kind == IrTypeKind.U32 ? IrType.U32 : IrType.I32;

  /// <summary>The numbers an <c>i64</c> can be: a constant, a value of at most 32 bits, and what is computed of them without overflow; <see langword="null"/> for any other.</summary>
  /// <param name="value">The expression.</param>
  public static (Int128 Least, Int128 Most)? RangeOf(IrExpr value) {
    if (value.Type.Kind != IrTypeKind.I64)
      return null;
    if (Leaf(value) is { } leaf)
      return Range(leaf.Type);
    if (value is IrConst constant)
      return (constant.Value, constant.Value);
    if (value is not IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } binary || RangeOf(binary.Left) is not var (a, b) || RangeOf(binary.Right) is not var (c, d))
      return null;

    // Two numbers of 64 bits have a product of at most 127.
    Int128[] ends = binary.Op switch {
      IrBinaryOp.Add => [a + c, b + d],
      IrBinaryOp.Subtract => [a - d, b - c],
      _ => [a * c, a * d, b * c, b * d]
    };
    var (least, most) = (ends.Min(), ends.Max());
    return least >= long.MinValue && most <= long.MaxValue ? (least, most) : null;
  }

  /// <summary>The number an integer constant is.</summary>
  /// <param name="constant">The constant.</param>
  public static Int128 ValueOf(IrConst constant)
    => constant.Type.IsSigned ? constant.Value : constant.Type.Bits == 64 ? unchecked((ulong)constant.Value) : unchecked((uint)constant.Value);

  /// <summary>The numbers an integer type holds.</summary>
  /// <param name="type">The type.</param>
  public static (Int128 Least, Int128 Most) Range(IrType type)
    => type.IsSigned ? (-(Int128.One << (type.Bits - 1)), (Int128.One << (type.Bits - 1)) - 1) : (0, (Int128.One << type.Bits) - 1);

  private static IrExpr? Cut(IrExpr value) => value switch {
    IrConst { Value: >= 0 and <= uint.MaxValue } constant => new IrConst(IrType.U32, constant.Value),
    IrBinary binary when Cut(binary.Left) is { } left && Cut(binary.Right) is { } right => new IrBinary(binary.Op, left, right),
    _ => Leaf(value) is { Type.Kind: IrTypeKind.U32 } leaf ? leaf : null
  };

}
