using System;
using System.Numerics;

namespace Polypiler.Core.Analysis.KnownBits;

/// <summary>
/// The transfer functions of the known-bits domain: from the known bits of the operands, the bits every
/// result has. Each operand is a fact of the result's width (or of its own width for a width change), not
/// <see cref="KnownBits.Unreachable"/>; a result is never stronger than what holds for every pair of
/// values the operands allow. The bitwise operations, the shifts by a constant and the width changes are
/// converted from PB-Compiler's <c>IrKnownBitsAnalysis</c> (see the notice beside this file); the
/// carry-aware addition and subtraction are the tnum operations of Vishwanathan et al. (CGO 2022).
/// </summary>
public static class KnownBitsTransfer {

  /// <summary>Bitwise and: 0 where either is 0, 1 where both are 1.</summary>
  public static KnownBits And(KnownBits left, KnownBits right)
    => new(left.Width, left.Zeros | right.Zeros, left.Ones & right.Ones);

  /// <summary>Bitwise or: 1 where either is 1, 0 where both are 0.</summary>
  public static KnownBits Or(KnownBits left, KnownBits right)
    => new(left.Width, left.Zeros & right.Zeros, left.Ones | right.Ones);

  /// <summary>Bitwise exclusive or: known where both are known.</summary>
  public static KnownBits Xor(KnownBits left, KnownBits right)
    => new(left.Width, (left.Zeros & right.Zeros) | (left.Ones & right.Ones), (left.Zeros & right.Ones) | (left.Ones & right.Zeros));

  /// <summary>Every bit inverted.</summary>
  public static KnownBits Not(KnownBits value) => new(value.Width, value.Ones, value.Zeros);

  /// <summary>
  /// The sum modulo 2^width: the tnum addition of Vishwanathan, Shachnai, Narayana and Nagarakatte,
  /// "Sound, Precise, and Fast Abstract Interpreters with Tnums" (CGO 2022), which they prove sound and
  /// optimal. The sum of the known ones and the sum of the unknown bits, added together, differ from the
  /// sum of the known ones exactly where some carry may differ; those bits and the unknown operand bits
  /// are unknown, every other bit is the bit of the sum of the known ones.
  /// </summary>
  public static KnownBits Add(KnownBits left, KnownBits right) {
    var mask = KnownBits.Mask(left.Width);
    var (leftUnknown, rightUnknown) = (~left.Known & mask, ~right.Known & mask);
    var sum = (left.Ones + right.Ones) & mask;
    var carries = ((sum + leftUnknown + rightUnknown) & mask) ^ sum;
    return Tnum(left.Width, sum, carries | leftUnknown | rightUnknown);
  }

  /// <summary>
  /// The difference modulo 2^width: the tnum subtraction of the same paper. The difference of the known
  /// ones, moved up by the left's unknown bits and down by the right's, differs between the two exactly
  /// where some borrow may differ.
  /// </summary>
  public static KnownBits Subtract(KnownBits left, KnownBits right) {
    var mask = KnownBits.Mask(left.Width);
    var (leftUnknown, rightUnknown) = (~left.Known & mask, ~right.Known & mask);
    var difference = (left.Ones - right.Ones) & mask;
    var borrows = ((difference + leftUnknown) & mask) ^ ((difference - rightUnknown) & mask);
    return Tnum(left.Width, difference, borrows | leftUnknown | rightUnknown);
  }

  /// <summary>The negation modulo 2^width: <c>0 − value</c>.</summary>
  public static KnownBits Negate(KnownBits value) => Subtract(KnownBits.Constant(value.Width, 0), value);

  /// <summary>A tnum - a value and the mask of its unknown bits - as known bits.</summary>
  private static KnownBits Tnum(int width, BigInteger value, BigInteger unknown) {
    var mask = KnownBits.Mask(width);
    var ones = value & ~unknown & mask;
    return new(width, ~(ones | unknown) & mask, ones);
  }

  /// <summary>The product modulo 2^width: its low zeros are the sum of the operands' (and the whole product of two constants).</summary>
  public static KnownBits Multiply(KnownBits left, KnownBits right) {
    if (left.IsConstant && right.IsConstant)
      return KnownBits.Constant(left.Width, left.Ones * right.Ones);

    return LowZeros(left.Width, left.CountMinTrailingZeros + right.CountMinTrailingZeros);
  }

  /// <summary>A shift towards the top by a count in <c>0 … width−1</c>: zeros come in at the bottom.</summary>
  public static KnownBits ShiftLeft(KnownBits value, int count) {
    var mask = KnownBits.Mask(value.Width);
    return new(value.Width, ((value.Zeros << count) | KnownBits.Mask(count)) & mask, (value.Ones << count) & mask);
  }

  /// <summary>A shift towards the bottom filling with zeros, by a count in <c>0 … width−1</c>.</summary>
  public static KnownBits ShiftRightLogical(KnownBits value, int count) {
    var high = KnownBits.Mask(value.Width) & ~KnownBits.Mask(value.Width - count);
    return new(value.Width, (value.Zeros >> count) | high, value.Ones >> count);
  }

  /// <summary>A shift towards the bottom copying the sign bit, by a count in <c>0 … width−1</c>: the copies are known when the sign is.</summary>
  public static KnownBits ShiftRightArithmetic(KnownBits value, int count) {
    var high = KnownBits.Mask(value.Width) & ~KnownBits.Mask(value.Width - count);
    var sign = BigInteger.One << (value.Width - 1);
    return new(value.Width,
      (value.Zeros >> count) | ((value.Zeros & sign).IsZero ? BigInteger.Zero : high),
      (value.Ones >> count) | ((value.Ones & sign).IsZero ? BigInteger.Zero : high));
  }

  /// <summary>A shift towards the top by a count anywhere in <c>0 … width−1</c>: only the low zeros every count keeps.</summary>
  public static KnownBits ShiftLeftByAny(KnownBits value) => LowZeros(value.Width, value.CountMinTrailingZeros);

  /// <summary>A logical shift towards the bottom by any count in <c>0 … width−1</c>: only the high zeros every count keeps.</summary>
  public static KnownBits ShiftRightLogicalByAny(KnownBits value) => HighBits(value.Width, value.CountMinLeadingZeros, true);

  /// <summary>An arithmetic shift towards the bottom by any count: the high bits equal to a known sign bit stay known.</summary>
  public static KnownBits ShiftRightArithmeticByAny(KnownBits value)
    => value.CountMinLeadingZeros > 0 ? HighBits(value.Width, value.CountMinLeadingZeros, true) : HighBits(value.Width, value.CountMinLeadingOnes, false);

  /// <summary>The low bits of a value at a narrower width.</summary>
  public static KnownBits Truncate(KnownBits value, int width) {
    var mask = KnownBits.Mask(width);
    return new(width, value.Zeros & mask, value.Ones & mask);
  }

  /// <summary>A value at a wider width with zeros above it.</summary>
  public static KnownBits ZeroExtend(KnownBits value, int width)
    => new(width, value.Zeros | (KnownBits.Mask(width) & ~KnownBits.Mask(value.Width)), value.Ones);

  /// <summary>A value at a wider width with copies of its sign bit above it; they are known when the sign is.</summary>
  public static KnownBits SignExtend(KnownBits value, int width) {
    var high = KnownBits.Mask(width) & ~KnownBits.Mask(value.Width);
    var sign = BigInteger.One << (value.Width - 1);
    return new(width,
      value.Zeros | ((value.Zeros & sign).IsZero ? BigInteger.Zero : high),
      value.Ones | ((value.Ones & sign).IsZero ? BigInteger.Zero : high));
  }

  /// <summary>A rotation towards the top by a count in <c>0 … width−1</c>: the masks rotate with the value.</summary>
  public static KnownBits RotateLeft(KnownBits value, int count) {
    var mask = KnownBits.Mask(value.Width);
    BigInteger Rotate(BigInteger bits) => ((bits << count) | (bits >> (value.Width - count))) & mask;
    return new(value.Width, Rotate(value.Zeros), Rotate(value.Ones));
  }

  /// <summary>The bits in the opposite order.</summary>
  public static KnownBits ReverseBits(KnownBits value) => Permute(value, value.Width, bit => value.Width - 1 - bit);

  /// <summary>The bytes in the opposite order, of a whole number of bytes.</summary>
  /// <exception cref="ArgumentException">The width is no whole number of bytes.</exception>
  public static KnownBits ReverseBytes(KnownBits value) {
    if (value.Width % 8 != 0)
      throw new ArgumentException($"A width of {value.Width} bits is no whole number of bytes.", nameof(value));

    return Permute(value, value.Width, bit => (value.Width / 8 - 1 - bit / 8) * 8 + bit % 8);
  }

  /// <summary>
  /// A count of the bits of a value of <paramref name="of"/> bits - set bits, leading or trailing zeros -
  /// as a value of <paramref name="width"/> bits: it lies in <c>0 … of</c>, so the bits above are 0.
  /// </summary>
  public static KnownBits Count(int of, int width) {
    // The bit length of the largest count, the width itself.
    var used = Math.Min(width, 32 - BitOperations.LeadingZeroCount((uint)of));
    return new(width, KnownBits.Mask(width) & ~KnownBits.Mask(used), BigInteger.Zero);
  }

  /// <summary>The bits below <paramref name="count"/> known 0.</summary>
  private static KnownBits LowZeros(int width, int count) => new(width, KnownBits.Mask(Math.Min(count, width)), BigInteger.Zero);

  /// <summary>The <paramref name="count"/> highest bits known 0 or known 1.</summary>
  private static KnownBits HighBits(int width, int count, bool zeros) {
    var high = KnownBits.Mask(width) & ~KnownBits.Mask(width - count);
    return zeros ? new(width, high, BigInteger.Zero) : new(width, BigInteger.Zero, high);
  }

  private static KnownBits Permute(KnownBits value, int width, Func<int, int> target) {
    var (zeros, ones) = (BigInteger.Zero, BigInteger.Zero);
    for (var bit = 0; bit < width; ++bit) {
      var moved = BigInteger.One << target(bit);
      if (!(value.Zeros >> bit).IsEven)
        zeros |= moved;
      if (!(value.Ones >> bit).IsEven)
        ones |= moved;
    }

    return new(width, zeros, ones);
  }

}
