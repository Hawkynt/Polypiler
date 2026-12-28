using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The whole numbers from one to another; an end at ±2^121 is open. A highest number of 2^120 stands for any below 2^128,
/// which an <see cref="Int128"/> does not hold (#3629); a lowest one is what it says.
/// </summary>
internal readonly record struct JvmWholeRange(Int128 Low, Int128 High) {

  /// <summary>As the highest number: any of 128 bits, without a sign.</summary>
  private static readonly Int128 _double = Int128.One << 120;

  private static readonly Int128 _open = Int128.One << 121;

  /// <summary>The ends a range that grows goes to before it is open.</summary>
  private static readonly Int128[] _ends = [0, byte.MaxValue, int.MaxValue, uint.MaxValue, (Int128.One << 53) - 1, long.MaxValue, ulong.MaxValue, _double, _open];

  /// <summary>Every whole number.</summary>
  public static JvmWholeRange All { get; } = new(-_open, _open);

  /// <summary>Every whole number that is not negative.</summary>
  public static JvmWholeRange Natural { get; } = new(0, _open);

  /// <summary>The numbers a <c>long</c> holds as unsigned bits.</summary>
  public static JvmWholeRange Word { get; } = Of(IrType.U64);

  /// <summary>The numbers two <c>long</c> hold as unsigned bits.</summary>
  public static JvmWholeRange Double { get; } = new(0, _double);

  /// <summary>The whole numbers a <c>double</c> tells apart.</summary>
  public static JvmWholeRange Exact { get; } = new(1 - (Int128.One << 53), (Int128.One << 53) - 1);

  public static JvmWholeRange Of(IrType type) => new(IrOperators.Minimum(type), IrOperators.Maximum(type));

  public static JvmWholeRange Of(Int128 value) => new(Int128.Clamp(value, -_open, _open), Int128.Clamp(value, -_open, _open));

  /// <summary>One number, or as much as is known of a large one.</summary>
  public static JvmWholeRange Of(BigInteger value)
    => BigInteger.Abs(value) < (BigInteger)_double ? new((Int128)value, (Int128)value)
      : value.Sign < 0 ? All
      : value.GetBitLength() <= 128 ? new(_double, _double)
      : Natural;

  public bool IsIn(JvmWholeRange other) => this.Low >= other.Low && this.High <= other.High;

  public JvmWholeRange With(JvmWholeRange other) => new(Int128.Min(this.Low, other.Low), Int128.Max(this.High, other.High));

  /// <summary>The numbers in both; <see langword="null"/> for none.</summary>
  public JvmWholeRange? And(JvmWholeRange other) => new JvmWholeRange(Int128.Max(this.Low, other.Low), Int128.Min(this.High, other.High)) is var both && both.Low <= both.High ? both : null;

  /// <summary>This range, or the one of a type that does not hold it: the operation wraps around.</summary>
  public JvmWholeRange Wrapped(IrType type) => type.IsBigInt || this.IsIn(Of(type)) ? this : Of(type);

  /// <summary>A range that holds this one and another one, and that grows a few times only.</summary>
  public JvmWholeRange Widened(JvmWholeRange other) => new(
    other.Low >= this.Low ? this.Low : -_ends.First(end => -end <= other.Low),
    other.High <= this.High ? this.High : _ends.First(end => end >= other.High));

  /// <summary>The numbers <c>x</c> of this range with <c>x op y</c> for some <c>y</c> of another one.</summary>
  public JvmWholeRange? Where(IrBinaryOp op, JvmWholeRange other) => op switch {
    IrBinaryOp.Less => this.And(new(-_open, Highest(other.High, -1))),
    IrBinaryOp.LessOrEqual => this.And(new(-_open, other.High)),
    IrBinaryOp.Greater => this.And(new(Lowest(other.Low, 1), _open)),
    IrBinaryOp.GreaterOrEqual => this.And(new(other.Low, _open)),
    IrBinaryOp.Equal => this.And(other),
    // Another number than one: only an end can go.
    _ when other.Low != other.High || other.High >= _double => this,
    _ => new JvmWholeRange(this.Low == other.Low ? this.Low + 1 : this.Low, this.High == other.Low ? this.High - 1 : this.High) is var rest && rest.Low <= rest.High ? rest : null
  };

  /// <summary>The results of an operator on whole numbers of any size; <see langword="null"/> for one that gives none.</summary>
  /// <param name="op">The operator, a division and a remainder truncating.</param>
  /// <param name="left">The left operands.</param>
  /// <param name="right">The right operands.</param>
  /// <returns>A range that holds them.</returns>
  public static JvmWholeRange Of(IrBinaryOp op, JvmWholeRange left, JvmWholeRange right) {
    var natural = left.Low >= 0 && right.Low >= 0;
    switch (op) {
      case IrBinaryOp.Add or IrBinaryOp.AddChecked:
        return left + right;
      case IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked:
        return left + -right;
      case IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked when left.Bits + right.Bits <= 120: {
        Int128[] products = [left.Low * right.Low, left.Low * right.High, left.High * right.Low, left.High * right.High];
        return new(products.Min(), products.Max());
      }
      case IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked when natural && left.Bits + right.Bits <= 128:
        return Double;
      case IrBinaryOp.And when left.Low >= 0 || right.Low >= 0:
        return new(0, left.Low < 0 ? right.High : right.Low < 0 ? left.High : Int128.Min(left.High, right.High));
      case IrBinaryOp.Or or IrBinaryOp.Xor when natural && Math.Max(left.Bits, right.Bits) is var bits and <= 128:
        return bits <= 120 ? new(0, (Int128.One << bits) - 1) : Double;
      case IrBinaryOp.ShiftLeft when left.Low >= 0 && right.Low >= 0 && right.High <= 120 && left.Bits + (int)right.High <= 120:
        return new(left.Low << (int)right.Low, left.High << (int)right.High);
      case IrBinaryOp.ShiftLeft when natural && right.High <= 128 && left.Bits + (int)right.High <= 128:
        return Double;
      case IrBinaryOp.ShiftRight when natural && left.High == _double:
        return right.Low < 8 ? Double : new(0, right.Low < 128 ? (Int128.One << (128 - (int)right.Low)) - 1 : 0);
      case IrBinaryOp.ShiftRight when left.Low >= 0 && right.Low >= 0:
        return new(0, left.High == _open ? _open : left.High >> (int)Int128.Min(right.Low, 126));
      case IrBinaryOp.Divide or IrBinaryOp.Remainder when natural:
        return new(0, op == IrBinaryOp.Divide || right.High == _open ? left.High : Int128.Min(left.High, Int128.Max(Highest(right.High, -1), 0)));
      case IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight when left.Low >= 0:
        return Natural;
      default:
        return natural ? Natural : All;
    }
  }

  /// <summary>The numbers of the other sign.</summary>
  public static JvmWholeRange operator -(JvmWholeRange value) => new(value.High == _double ? -_open : -value.High, -value.Low);

  /// <summary>The sums of the numbers of two ranges.</summary>
  public static JvmWholeRange operator +(JvmWholeRange left, JvmWholeRange right) => new(Lowest(left.Low, right.Low), Highest(left.High, right.High));

  /// <summary>How many bits the largest of the numbers has, without a sign; more than any limit where it is open.</summary>
  private int Bits => this.Low == -_open || this.High == _open ? int.MaxValue / 2 : this.High == _double ? 128 : (int)Int128.Log2(Int128.Max(Int128.Max(-this.Low, this.High), 1)) + 1;

  /// <summary>The lowest sum of two numbers of which these are the lowest.</summary>
  private static Int128 Lowest(Int128 left, Int128 right) => left == -_open || right == -_open || left + right <= -_double ? -_open : Int128.Min(left + right, _double);

  /// <summary>The highest sum of two numbers of which these are the highest.</summary>
  private static Int128 Highest(Int128 left, Int128 right)
    => left == _open || right == _open || Int128.Max(left, right) == _double && Int128.Min(left, right) > 0 ? _open
      : Int128.Max(left, right) == _double ? _double
      : Int128.Min(left + right, _double);

}
