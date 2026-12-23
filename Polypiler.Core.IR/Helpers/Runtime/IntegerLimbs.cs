// SPDX-License-Identifier: MIT
using System;

namespace Polypiler.Core.IR;

/// <summary>
/// The integer arithmetic of 32 and 64 bits over limbs of a narrow width, for a profile whose widest
/// native integer is narrower (ADR 0303, the runtime library of ADR 0301): 8-bit limbs for a byte
/// machine, 4-bit limbs for the digits of DOS Batch. The limb width is a parameter of every helper, 1 to
/// 8 bits and a divisor of 8; limbs are little-endian, the limb at bit <c>i * width</c> the
/// <c>i</c>-th. A helper reads a limb with <see cref="IrIntrinsicOp.Limb"/> and writes one with
/// <see cref="IrIntrinsicOp.WithLimb"/>, and computes on <c>byte</c> and <c>bool</c> alone: every
/// operation takes values within a byte, and a result that may leave it is cut back to a byte at once,
/// so that a target computes each as one operation on its narrowest integer and the legalization of
/// such a profile finds nothing in a helper to replace. The operations are those of the nibble tables
/// of DOS Batch (ADR 0303): sum, difference, the bitwise operations, shifts and comparisons; a
/// product of two limbs is shifted in and added, and the width, which divides 8, takes the place of a
/// division by it. Signed values are their unsigned patterns,
/// the sign the top bit of the top limb. The algorithms are those of multiple-precision arithmetic
/// (D. E. Knuth, The Art of Computer Programming, vol. 2, section 4.3.1): carries and borrows from the
/// lowest limb up, the schoolbook product, and the division bit by bit, which restores. The traps are
/// those of the IR: a zero divisor, a quotient outside the type, a checked result outside the type.
/// </summary>
public static partial class HelperOperations {

  /// <summary>The largest limb of a width: its <paramref name="width"/> lowest bits set.</summary>
  /// <param name="width">The limb width, 1 to 8.</param>
  public static byte LimbMask(byte width) {
    byte mask = 0;
    for (byte bit = 0; bit < width; bit++)
      mask = (byte)((byte)(mask << 1) | 1);
    return mask;
  }

  /// <summary>The high limb of the product of two limbs, which takes twice the width: shifted in bit by bit and added.</summary>
  /// <param name="left">The first factor, a limb.</param>
  /// <param name="right">The second factor, a limb.</param>
  /// <param name="width">The limb width, 1 to 8.</param>
  public static byte LimbProductHigh(byte left, byte right, byte width) {
    var mask = LimbMask(width);
    byte high = 0;
    byte low = 0;
    var bit = width;
    while (bit > 0) {
      bit--;
      // The product so far times two: the top bit of the low limb moves into the high one.
      high = (byte)((byte)((byte)(high << 1) | (byte)(low >> (byte)(width - 1))) & mask);
      low = (byte)((byte)(low << 1) & mask);
      if (((right >> bit) & 1) != 0) {
        var carry = low > (byte)(mask - left);
        low = (byte)((byte)(low + left) & mask);
        if (carry)
          high = (byte)((byte)(high + 1) & mask);
      }
    }

    return high;
  }

  /// <summary>
  /// The quotient or the remainder of two bytes, bit by bit as the division of the limbs restores: the
  /// division of a profile whose narrowest integer has none.
  /// </summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <param name="remainder">Whether the remainder is wanted rather than the quotient.</param>
  /// <exception cref="DivideByZeroException">The divisor is 0.</exception>
  public static byte DivisionOfBytes(byte dividend, byte divisor, bool remainder) {
    if (divisor == 0)
      throw new DivideByZeroException("divide by zero");

    byte quotient = 0;
    byte rest = 0;
    byte bit = 8;
    while (bit > 0) {
      bit--;
      // The rest stays below the divisor, so twice it plus one bit still fits a byte only below 128:
      // a rest of 128 or more is greater than any divisor once doubled, and the divisor is subtracted.
      var over = rest > 127;
      rest = (byte)((byte)(rest << 1) | (byte)((byte)(dividend >> bit) & 1));
      if (over || rest >= divisor) {
        rest = (byte)(rest - divisor);
        quotient = (byte)(quotient | (byte)(1 << bit));
      }
    }

    return remainder ? rest : quotient;
  }

  /// <summary>The quotient of two bytes.</summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <exception cref="DivideByZeroException">The divisor is 0.</exception>
  public static byte DivideBytes(byte dividend, byte divisor) => DivisionOfBytes(dividend, divisor, false);

  /// <summary>The remainder of two bytes.</summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <exception cref="DivideByZeroException">The divisor is 0.</exception>
  public static byte RemainderBytes(byte dividend, byte divisor) => DivisionOfBytes(dividend, divisor, true);

  /// <summary>The low limb of the product of two limbs: shifted in bit by bit and added, the bits above the width dropped.</summary>
  /// <param name="left">The first factor, a limb.</param>
  /// <param name="right">The second factor, a limb.</param>
  /// <param name="width">The limb width, 1 to 8.</param>
  public static byte LimbProductLow(byte left, byte right, byte width) {
    var mask = LimbMask(width);
    byte low = 0;
    var bit = width;
    while (bit > 0) {
      bit--;
      low = (byte)((byte)(low << 1) & mask);
      if (((right >> bit) & 1) != 0)
        low = (byte)((byte)(low + left) & mask);
    }

    return low;
  }


  /// <summary>Whether the pattern of 32 bits is negative read as signed: the top bit of the top limb.</summary>
  /// <param name="value">The value.</param>
  /// <param name="width">The limb width.</param>
  public static bool IsNegativeLimbs32(uint value, byte width) => IntrinsicLimb32(value, 32 - 1, 1) != 0;

  /// <summary>The sum of two integers of 32 bits, wrapped around: the carry runs from the lowest limb up.</summary>
  /// <param name="left">The first summand.</param>
  /// <param name="right">The second summand.</param>
  /// <param name="width">The limb width.</param>
  public static uint AddLimbs32(uint left, uint right, byte width) {
    var mask = LimbMask(width);
    uint sum = 0;
    var carry = false;
    for (byte at = 0; at < 32; at = (byte)(at + width)) {
      var a = IntrinsicLimb32(left, at, width);
      var b = IntrinsicLimb32(right, at, width);
      var room = (byte)(mask - b);
      var limb = (byte)((byte)((byte)(a + b) + (carry ? 1 : 0)) & mask);
      carry = a > room || (a == room && carry);
      sum = IntrinsicWithLimb32(sum, at, width, limb);
    }

    return sum;
  }

  /// <summary>The difference of two integers of 32 bits, wrapped around: the borrow runs from the lowest limb up.</summary>
  /// <param name="left">The minuend.</param>
  /// <param name="right">The subtrahend.</param>
  /// <param name="width">The limb width.</param>
  public static uint SubtractLimbs32(uint left, uint right, byte width) {
    var mask = LimbMask(width);
    uint difference = 0;
    var borrow = false;
    for (byte at = 0; at < 32; at = (byte)(at + width)) {
      var a = IntrinsicLimb32(left, at, width);
      var b = IntrinsicLimb32(right, at, width);
      var limb = (byte)((byte)((byte)(a - b) - (borrow ? 1 : 0)) & mask);
      borrow = a < b || (a == b && borrow);
      difference = IntrinsicWithLimb32(difference, at, width, limb);
    }

    return difference;
  }

  /// <summary>The negation of an integer of 32 bits, wrapped around: 0 minus it.</summary>
  /// <param name="value">The value.</param>
  /// <param name="width">The limb width.</param>
  public static uint NegateLimbs32(uint value, byte width) => SubtractLimbs32(0, value, width);

  /// <summary>The complement of an integer of 32 bits, limb by limb.</summary>
  /// <param name="value">The value.</param>
  /// <param name="width">The limb width.</param>
  public static uint NotLimbs32(uint value, byte width) {
    var mask = LimbMask(width);
    uint result = 0;
    for (byte at = 0; at < 32; at = (byte)(at + width))
      result = IntrinsicWithLimb32(result, at, width, (byte)(mask ^ IntrinsicLimb32(value, at, width)));
    return result;
  }

  /// <summary>The bitwise and of two integers of 32 bits, limb by limb.</summary>
  /// <param name="left">The first value.</param>
  /// <param name="right">The second value.</param>
  /// <param name="width">The limb width.</param>
  public static uint AndLimbs32(uint left, uint right, byte width) {
    uint result = 0;
    for (byte at = 0; at < 32; at = (byte)(at + width))
      result = IntrinsicWithLimb32(result, at, width, (byte)(IntrinsicLimb32(left, at, width) & IntrinsicLimb32(right, at, width)));
    return result;
  }

  /// <summary>The bitwise or of two integers of 32 bits, limb by limb.</summary>
  /// <param name="left">The first value.</param>
  /// <param name="right">The second value.</param>
  /// <param name="width">The limb width.</param>
  public static uint OrLimbs32(uint left, uint right, byte width) {
    uint result = 0;
    for (byte at = 0; at < 32; at = (byte)(at + width))
      result = IntrinsicWithLimb32(result, at, width, (byte)(IntrinsicLimb32(left, at, width) | IntrinsicLimb32(right, at, width)));
    return result;
  }

  /// <summary>The bitwise exclusive or of two integers of 32 bits, limb by limb.</summary>
  /// <param name="left">The first value.</param>
  /// <param name="right">The second value.</param>
  /// <param name="width">The limb width.</param>
  public static uint XorLimbs32(uint left, uint right, byte width) {
    uint result = 0;
    for (byte at = 0; at < 32; at = (byte)(at + width))
      result = IntrinsicWithLimb32(result, at, width, (byte)(IntrinsicLimb32(left, at, width) ^ IntrinsicLimb32(right, at, width)));
    return result;
  }

  /// <summary>
  /// The order of two integers of 32 bits: 0 where the first is less, 1 where they are equal, 2 where
  /// it is greater. The limbs are compared from the lowest up, each that differs deciding over those
  /// below it, so that the passes are counted and a profile unrolls them. Read as signed, the sign bits
  /// of the top limbs are flipped first, which orders the negative values below the others.
  /// </summary>
  /// <param name="left">The first value.</param>
  /// <param name="right">The second value.</param>
  /// <param name="signed">Whether the values are read as signed.</param>
  /// <param name="width">The limb width.</param>
  public static byte CompareLimbs32(uint left, uint right, bool signed, byte width) {
    var sign = signed ? (byte)(1 << (byte)(width - 1)) : (byte)0;
    byte order = 1;
    for (byte at = 0; at < 32; at = (byte)(at + width)) {
      var a = IntrinsicLimb32(left, at, width);
      var b = IntrinsicLimb32(right, at, width);
      if (at == (byte)(32 - width)) {
        a = (byte)(a ^ sign);
        b = (byte)(b ^ sign);
      }

      if (a != b)
        order = a < b ? (byte)0 : (byte)2;
    }

    return order;
  }

  /// <summary>The order of two integers of 32 bits as a comparison gives it: -1, 0 or 1, chosen rather than computed.</summary>
  /// <param name="left">The first value.</param>
  /// <param name="right">The second value.</param>
  /// <param name="signed">Whether the values are read as signed.</param>
  /// <param name="width">The limb width.</param>
  public static int OrderLimbs32(uint left, uint right, bool signed, byte width) {
    var order = CompareLimbs32(left, right, signed, width);
    return order == 0 ? -1 : order == 1 ? 0 : 1;
  }

  /// <summary>Whether two integers of 32 bits are equal.</summary>
  /// <param name="left">The first value.</param>
  /// <param name="right">The second value.</param>
  /// <param name="width">The limb width.</param>
  public static bool EqualLimbs32(uint left, uint right, byte width) => CompareLimbs32(left, right, false, width) == 1;

  /// <summary>An integer of 32 bits shifted to the left, zeros coming in; the count is taken modulo 32: whole limbs first, then the bits within one.</summary>
  /// <param name="value">The value.</param>
  /// <param name="count">The number of bits, of which the lowest byte counts.</param>
  /// <param name="width">The limb width.</param>
  public static uint ShiftLeftLimbs32(uint value, byte count, byte width) {
    count = (byte)(count & 31);
    var mask = LimbMask(width);
    // The width divides 8, so the bits within a limb are the count's lowest bits and the rest whole limbs.
    var bits = (byte)(count & (byte)(width - 1));
    var whole = (byte)(count - bits);
    uint moved = 0;
    for (byte at = 0; at < 32; at = (byte)(at + width))
      if (at >= whole)
        moved = IntrinsicWithLimb32(moved, at, width, IntrinsicLimb32(value, (byte)(at - whole), width));
    if (bits == 0)
      return moved;

    uint result = 0;
    byte carry = 0;
    for (byte at = 0; at < 32; at = (byte)(at + width)) {
      var limb = IntrinsicLimb32(moved, at, width);
      result = IntrinsicWithLimb32(result, at, width, (byte)((byte)((byte)(limb << bits) | carry) & mask));
      carry = (byte)(limb >> (byte)(width - bits));
    }

    return result;
  }

  /// <summary>
  /// An integer of 32 bits shifted to the right, the count taken modulo 32: zeros coming in, or read as
  /// signed copies of the sign bit; whole limbs first, then the bits within one, from the top limb down.
  /// </summary>
  /// <param name="value">The value.</param>
  /// <param name="count">The number of bits, of which the lowest byte counts.</param>
  /// <param name="arithmetic">Whether the sign comes in rather than zeros.</param>
  /// <param name="width">The limb width.</param>
  public static uint ShiftRightLimbs32(uint value, byte count, bool arithmetic, byte width) {
    count = (byte)(count & 31);
    var mask = LimbMask(width);
    var fill = arithmetic && (IntrinsicLimb32(value, 32 - 1, 1) != 0) ? mask : (byte)0;
    var bits = (byte)(count & (byte)(width - 1));
    var whole = (byte)(count - bits);
    var rest = (byte)(32 - whole);
    uint moved = 0;
    for (byte at = 0; at < 32; at = (byte)(at + width))
      moved = IntrinsicWithLimb32(moved, at, width, at < rest ? IntrinsicLimb32(value, (byte)(at + whole), width) : fill);
    if (bits == 0)
      return moved;

    uint result = 0;
    var carry = (byte)((byte)(fill << (byte)(width - bits)) & mask);
    for (byte down = 0; down < 32; down = (byte)(down + width)) {
      var top = (byte)((byte)(32 - width) - down);
      var limb = IntrinsicLimb32(moved, top, width);
      result = IntrinsicWithLimb32(result, top, width, (byte)((byte)(limb >> bits) | carry));
      carry = (byte)((byte)(limb << (byte)(width - bits)) & mask);
    }

    return result;
  }

  /// <summary>An integer of 32 bits shifted to the right, zeros coming in; the count is taken modulo 32.</summary>
  /// <param name="value">The value.</param>
  /// <param name="count">The number of bits, of which the lowest byte counts.</param>
  /// <param name="width">The limb width.</param>
  public static uint ShiftRightLogicalLimbs32(uint value, byte count, byte width) => ShiftRightLimbs32(value, count, false, width);

  /// <summary>An integer of 32 bits read as signed shifted to the right, the sign coming in; the count is taken modulo 32.</summary>
  /// <param name="value">The value.</param>
  /// <param name="count">The number of bits, of which the lowest byte counts.</param>
  /// <param name="width">The limb width.</param>
  public static uint ShiftRightArithmeticLimbs32(uint value, byte count, byte width) => ShiftRightLimbs32(value, count, true, width);

  /// <summary>
  /// The product of two integers of 32 bits, wrapped around: the schoolbook product, each limb of the
  /// first times each of the second that reaches a limb of the result, the high limb of each partial
  /// product carried on.
  /// </summary>
  /// <param name="left">The first factor.</param>
  /// <param name="right">The second factor.</param>
  /// <param name="width">The limb width.</param>
  public static uint MultiplyLimbs32(uint left, uint right, byte width) {
    var mask = LimbMask(width);
    uint product = 0;
    for (byte i = 0; i < 32; i = (byte)(i + width)) {
      var a = IntrinsicLimb32(left, i, width);
      if (a == 0)
        continue;

      byte carry = 0;
      for (byte j = 0; (byte)(i + j) < 32; j = (byte)(j + width)) {
        var at = (byte)(i + j);
        var b = IntrinsicLimb32(right, j, width);
        var high = LimbProductHigh(a, b, width);
        var low = LimbProductLow(a, b, width);
        // low + the limb of the result + the carry, each sum's carry into the high limb, which cannot overflow.
        var limb = IntrinsicLimb32(product, at, width);
        if (low > (byte)(mask - limb))
          high = (byte)(high + 1);
        low = (byte)((byte)(low + limb) & mask);
        if (low > (byte)(mask - carry))
          high = (byte)(high + 1);
        low = (byte)((byte)(low + carry) & mask);
        product = IntrinsicWithLimb32(product, at, width, low);
        carry = high;
      }
    }

    return product;
  }

  /// <summary>
  /// The quotient or the remainder of two unsigned integers of 32 bits, bit by bit: the remainder takes
  /// in the next bit of the dividend and gives up the divisor where it holds it, a bit of the quotient.
  /// The remainder never holds more bits than the dividend above the bit taken in, so it stays within
  /// 32 bits.
  /// </summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <param name="remainder">Whether the remainder is wanted rather than the quotient.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="DivideByZeroException">The divisor is 0.</exception>
  public static uint DivideLimbs32(uint dividend, uint divisor, bool remainder, byte width) {
    if (CompareLimbs32(divisor, 0, false, width) == 1)
      throw new DivideByZeroException("divide by zero");

    var mask = LimbMask(width);
    uint quotient = 0;
    uint rest = 0;
    byte bit = 32;
    while (bit > 0) {
      bit--;
      // The remainder shifted up by one, the bit of the dividend coming in.
      var carry = IntrinsicLimb32(dividend, bit, 1);
      for (byte at = 0; at < 32; at = (byte)(at + width)) {
        var limb = IntrinsicLimb32(rest, at, width);
        rest = IntrinsicWithLimb32(rest, at, width, (byte)((byte)((byte)(limb << 1) | carry) & mask));
        carry = (byte)(limb >> (byte)(width - 1));
      }

      if (CompareLimbs32(rest, divisor, false, width) != 0) {
        rest = SubtractLimbs32(rest, divisor, width);
        quotient = IntrinsicWithLimb32(quotient, bit, 1, 1);
      }
    }

    return remainder ? rest : quotient;
  }

  /// <summary>The quotient of two unsigned integers of 32 bits.</summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="DivideByZeroException">The divisor is 0.</exception>
  public static uint DivideUnsignedLimbs32(uint dividend, uint divisor, byte width) => DivideLimbs32(dividend, divisor, false, width);

  /// <summary>The remainder of two unsigned integers of 32 bits.</summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="DivideByZeroException">The divisor is 0.</exception>
  public static uint RemainderUnsignedLimbs32(uint dividend, uint divisor, byte width) => DivideLimbs32(dividend, divisor, true, width);

  /// <summary>The magnitude of a pattern of 32 bits read as signed, as an unsigned one: the smallest value is its own.</summary>
  /// <param name="value">The value.</param>
  /// <param name="width">The limb width.</param>
  public static uint MagnitudeLimbs32(uint value, byte width) => (IntrinsicLimb32(value, 32 - 1, 1) != 0) ? SubtractLimbs32(0, value, width) : value;

  /// <summary>Traps where a signed quotient of 32 bits leaves the type: the smallest value divided by -1.</summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The dividend is the smallest value and the divisor -1.</exception>
  public static void CheckQuotientLimbs32(uint dividend, uint divisor, byte width) {
    if (CompareLimbs32(divisor, 0xFFFFFFFFu, false, width) == 1 && CompareLimbs32(dividend, 0x80000000u, false, width) == 1)
      throw new OverflowException("integer overflow");
  }

  /// <summary>The quotient of two signed integers of 32 bits, rounded towards zero.</summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="DivideByZeroException">The divisor is 0.</exception>
  /// <exception cref="OverflowException">The dividend is the smallest value and the divisor -1.</exception>
  public static uint DivideSignedLimbs32(uint dividend, uint divisor, byte width) {
    var quotient = DivideLimbs32(MagnitudeLimbs32(dividend, width), MagnitudeLimbs32(divisor, width), false, width);
    CheckQuotientLimbs32(dividend, divisor, width);
    return (IntrinsicLimb32(dividend, 32 - 1, 1) != 0) != (IntrinsicLimb32(divisor, 32 - 1, 1) != 0) ? SubtractLimbs32(0, quotient, width) : quotient;
  }

  /// <summary>The remainder of two signed integers of 32 bits, which has the sign of the dividend.</summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="DivideByZeroException">The divisor is 0.</exception>
  /// <exception cref="OverflowException">The dividend is the smallest value and the divisor -1.</exception>
  public static uint RemainderSignedLimbs32(uint dividend, uint divisor, byte width) {
    var rest = DivideLimbs32(MagnitudeLimbs32(dividend, width), MagnitudeLimbs32(divisor, width), true, width);
    CheckQuotientLimbs32(dividend, divisor, width);
    return (IntrinsicLimb32(dividend, 32 - 1, 1) != 0) ? SubtractLimbs32(0, rest, width) : rest;
  }

  /// <summary>The sum of two unsigned integers of 32 bits, which traps where it wraps: where it is less than a summand.</summary>
  /// <param name="left">The first summand.</param>
  /// <param name="right">The second summand.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The sum leaves the type.</exception>
  public static uint AddCheckedUnsignedLimbs32(uint left, uint right, byte width) {
    var sum = AddLimbs32(left, right, width);
    if (CompareLimbs32(sum, left, false, width) == 0)
      throw new OverflowException("integer overflow");
    return sum;
  }

  /// <summary>The sum of two signed integers of 32 bits, which traps where it leaves the type: summands of one sign, a sum of the other.</summary>
  /// <param name="left">The first summand.</param>
  /// <param name="right">The second summand.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The sum leaves the type.</exception>
  public static uint AddCheckedSignedLimbs32(uint left, uint right, byte width) {
    var sum = AddLimbs32(left, right, width);
    var negative = (IntrinsicLimb32(left, 32 - 1, 1) != 0);
    if (negative == (IntrinsicLimb32(right, 32 - 1, 1) != 0) && negative != (IntrinsicLimb32(sum, 32 - 1, 1) != 0))
      throw new OverflowException("integer overflow");
    return sum;
  }

  /// <summary>The difference of two unsigned integers of 32 bits, which traps where the subtrahend is the greater.</summary>
  /// <param name="left">The minuend.</param>
  /// <param name="right">The subtrahend.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The difference leaves the type.</exception>
  public static uint SubtractCheckedUnsignedLimbs32(uint left, uint right, byte width) {
    if (CompareLimbs32(left, right, false, width) == 0)
      throw new OverflowException("integer overflow");
    return SubtractLimbs32(left, right, width);
  }

  /// <summary>The difference of two signed integers of 32 bits, which traps where it leaves the type: operands of two signs, a difference of the subtrahend's.</summary>
  /// <param name="left">The minuend.</param>
  /// <param name="right">The subtrahend.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The difference leaves the type.</exception>
  public static uint SubtractCheckedSignedLimbs32(uint left, uint right, byte width) {
    var difference = SubtractLimbs32(left, right, width);
    var negative = (IntrinsicLimb32(left, 32 - 1, 1) != 0);
    if (negative != (IntrinsicLimb32(right, 32 - 1, 1) != 0) && negative != (IntrinsicLimb32(difference, 32 - 1, 1) != 0))
      throw new OverflowException("integer overflow");
    return difference;
  }

  /// <summary>The product of two unsigned integers of 32 bits, which traps where it wraps: where dividing it by a factor that is not 0 does not give the other.</summary>
  /// <param name="left">The first factor.</param>
  /// <param name="right">The second factor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The product leaves the type.</exception>
  public static uint MultiplyCheckedUnsignedLimbs32(uint left, uint right, byte width) {
    var product = MultiplyLimbs32(left, right, width);
    if (CompareLimbs32(left, 0, false, width) != 1 && CompareLimbs32(DivideLimbs32(product, left, false, width), right, false, width) != 1)
      throw new OverflowException("integer overflow");
    return product;
  }

  /// <summary>
  /// The product of two signed integers of 32 bits, which traps where it leaves the type: the smallest
  /// value times -1, or a product that divided by a factor that is not 0 does not give the other.
  /// </summary>
  /// <param name="left">The first factor.</param>
  /// <param name="right">The second factor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The product leaves the type.</exception>
  public static uint MultiplyCheckedSignedLimbs32(uint left, uint right, byte width) {
    var product = MultiplyLimbs32(left, right, width);
    var leftMinusOne = CompareLimbs32(left, 0xFFFFFFFFu, false, width) == 1;
    var rightMinusOne = CompareLimbs32(right, 0xFFFFFFFFu, false, width) == 1;
    if ((leftMinusOne && CompareLimbs32(right, 0x80000000u, false, width) == 1) || (rightMinusOne && CompareLimbs32(left, 0x80000000u, false, width) == 1))
      throw new OverflowException("integer overflow");
    if (CompareLimbs32(left, 0, false, width) != 1 && CompareLimbs32(DivideSignedLimbs32(product, left, width), right, false, width) != 1)
      throw new OverflowException("integer overflow");
    return product;
  }

  /// <summary>
  /// A value of 32 bits sign-extended from a narrower width it was zero-extended from: where the top bit
  /// of that width is set, every limb above it is all ones. The width is a multiple of the limb width.
  /// </summary>
  /// <param name="value">The value, its bits above <paramref name="from"/> zero.</param>
  /// <param name="from">The width of the source, a multiple of the limb width below 32.</param>
  /// <param name="width">The limb width.</param>
  public static uint SignExtendLimbs32(uint value, byte from, byte width) {
    if (IntrinsicLimb32(value, (byte)(from - 1), 1) == 0)
      return value;

    var mask = LimbMask(width);
    var result = value;
    for (var at = from; at < 32; at = (byte)(at + width))
      result = IntrinsicWithLimb32(result, at, width, mask);
    return result;
  }

  /// <summary>Whether the pattern of 64 bits is negative read as signed: the top bit of the top limb.</summary>
  /// <param name="value">The value.</param>
  /// <param name="width">The limb width.</param>
  public static bool IsNegativeLimbs64(ulong value, byte width) => IntrinsicLimb64(value, 64 - 1, 1) != 0;

  /// <summary>The sum of two integers of 64 bits, wrapped around: the carry runs from the lowest limb up.</summary>
  /// <param name="left">The first summand.</param>
  /// <param name="right">The second summand.</param>
  /// <param name="width">The limb width.</param>
  public static ulong AddLimbs64(ulong left, ulong right, byte width) {
    var mask = LimbMask(width);
    ulong sum = 0;
    var carry = false;
    for (byte at = 0; at < 64; at = (byte)(at + width)) {
      var a = IntrinsicLimb64(left, at, width);
      var b = IntrinsicLimb64(right, at, width);
      var room = (byte)(mask - b);
      var limb = (byte)((byte)((byte)(a + b) + (carry ? 1 : 0)) & mask);
      carry = a > room || (a == room && carry);
      sum = IntrinsicWithLimb64(sum, at, width, limb);
    }

    return sum;
  }

  /// <summary>The difference of two integers of 64 bits, wrapped around: the borrow runs from the lowest limb up.</summary>
  /// <param name="left">The minuend.</param>
  /// <param name="right">The subtrahend.</param>
  /// <param name="width">The limb width.</param>
  public static ulong SubtractLimbs64(ulong left, ulong right, byte width) {
    var mask = LimbMask(width);
    ulong difference = 0;
    var borrow = false;
    for (byte at = 0; at < 64; at = (byte)(at + width)) {
      var a = IntrinsicLimb64(left, at, width);
      var b = IntrinsicLimb64(right, at, width);
      var limb = (byte)((byte)((byte)(a - b) - (borrow ? 1 : 0)) & mask);
      borrow = a < b || (a == b && borrow);
      difference = IntrinsicWithLimb64(difference, at, width, limb);
    }

    return difference;
  }

  /// <summary>The negation of an integer of 64 bits, wrapped around: 0 minus it.</summary>
  /// <param name="value">The value.</param>
  /// <param name="width">The limb width.</param>
  public static ulong NegateLimbs64(ulong value, byte width) => SubtractLimbs64(0, value, width);

  /// <summary>The complement of an integer of 64 bits, limb by limb.</summary>
  /// <param name="value">The value.</param>
  /// <param name="width">The limb width.</param>
  public static ulong NotLimbs64(ulong value, byte width) {
    var mask = LimbMask(width);
    ulong result = 0;
    for (byte at = 0; at < 64; at = (byte)(at + width))
      result = IntrinsicWithLimb64(result, at, width, (byte)(mask ^ IntrinsicLimb64(value, at, width)));
    return result;
  }

  /// <summary>The bitwise and of two integers of 64 bits, limb by limb.</summary>
  /// <param name="left">The first value.</param>
  /// <param name="right">The second value.</param>
  /// <param name="width">The limb width.</param>
  public static ulong AndLimbs64(ulong left, ulong right, byte width) {
    ulong result = 0;
    for (byte at = 0; at < 64; at = (byte)(at + width))
      result = IntrinsicWithLimb64(result, at, width, (byte)(IntrinsicLimb64(left, at, width) & IntrinsicLimb64(right, at, width)));
    return result;
  }

  /// <summary>The bitwise or of two integers of 64 bits, limb by limb.</summary>
  /// <param name="left">The first value.</param>
  /// <param name="right">The second value.</param>
  /// <param name="width">The limb width.</param>
  public static ulong OrLimbs64(ulong left, ulong right, byte width) {
    ulong result = 0;
    for (byte at = 0; at < 64; at = (byte)(at + width))
      result = IntrinsicWithLimb64(result, at, width, (byte)(IntrinsicLimb64(left, at, width) | IntrinsicLimb64(right, at, width)));
    return result;
  }

  /// <summary>The bitwise exclusive or of two integers of 64 bits, limb by limb.</summary>
  /// <param name="left">The first value.</param>
  /// <param name="right">The second value.</param>
  /// <param name="width">The limb width.</param>
  public static ulong XorLimbs64(ulong left, ulong right, byte width) {
    ulong result = 0;
    for (byte at = 0; at < 64; at = (byte)(at + width))
      result = IntrinsicWithLimb64(result, at, width, (byte)(IntrinsicLimb64(left, at, width) ^ IntrinsicLimb64(right, at, width)));
    return result;
  }

  /// <summary>
  /// The order of two integers of 64 bits: 0 where the first is less, 1 where they are equal, 2 where
  /// it is greater. The limbs are compared from the lowest up, each that differs deciding over those
  /// below it, so that the passes are counted and a profile unrolls them. Read as signed, the sign bits
  /// of the top limbs are flipped first, which orders the negative values below the others.
  /// </summary>
  /// <param name="left">The first value.</param>
  /// <param name="right">The second value.</param>
  /// <param name="signed">Whether the values are read as signed.</param>
  /// <param name="width">The limb width.</param>
  public static byte CompareLimbs64(ulong left, ulong right, bool signed, byte width) {
    var sign = signed ? (byte)(1 << (byte)(width - 1)) : (byte)0;
    byte order = 1;
    for (byte at = 0; at < 64; at = (byte)(at + width)) {
      var a = IntrinsicLimb64(left, at, width);
      var b = IntrinsicLimb64(right, at, width);
      if (at == (byte)(64 - width)) {
        a = (byte)(a ^ sign);
        b = (byte)(b ^ sign);
      }

      if (a != b)
        order = a < b ? (byte)0 : (byte)2;
    }

    return order;
  }

  /// <summary>The order of two integers of 64 bits as a comparison gives it: -1, 0 or 1, chosen rather than computed.</summary>
  /// <param name="left">The first value.</param>
  /// <param name="right">The second value.</param>
  /// <param name="signed">Whether the values are read as signed.</param>
  /// <param name="width">The limb width.</param>
  public static int OrderLimbs64(ulong left, ulong right, bool signed, byte width) {
    var order = CompareLimbs64(left, right, signed, width);
    return order == 0 ? -1 : order == 1 ? 0 : 1;
  }

  /// <summary>Whether two integers of 64 bits are equal.</summary>
  /// <param name="left">The first value.</param>
  /// <param name="right">The second value.</param>
  /// <param name="width">The limb width.</param>
  public static bool EqualLimbs64(ulong left, ulong right, byte width) => CompareLimbs64(left, right, false, width) == 1;

  /// <summary>An integer of 64 bits shifted to the left, zeros coming in; the count is taken modulo 64: whole limbs first, then the bits within one.</summary>
  /// <param name="value">The value.</param>
  /// <param name="count">The number of bits, of which the lowest byte counts.</param>
  /// <param name="width">The limb width.</param>
  public static ulong ShiftLeftLimbs64(ulong value, byte count, byte width) {
    count = (byte)(count & 63);
    var mask = LimbMask(width);
    // The width divides 8, so the bits within a limb are the count's lowest bits and the rest whole limbs.
    var bits = (byte)(count & (byte)(width - 1));
    var whole = (byte)(count - bits);
    ulong moved = 0;
    for (byte at = 0; at < 64; at = (byte)(at + width))
      if (at >= whole)
        moved = IntrinsicWithLimb64(moved, at, width, IntrinsicLimb64(value, (byte)(at - whole), width));
    if (bits == 0)
      return moved;

    ulong result = 0;
    byte carry = 0;
    for (byte at = 0; at < 64; at = (byte)(at + width)) {
      var limb = IntrinsicLimb64(moved, at, width);
      result = IntrinsicWithLimb64(result, at, width, (byte)((byte)((byte)(limb << bits) | carry) & mask));
      carry = (byte)(limb >> (byte)(width - bits));
    }

    return result;
  }

  /// <summary>
  /// An integer of 64 bits shifted to the right, the count taken modulo 64: zeros coming in, or read as
  /// signed copies of the sign bit; whole limbs first, then the bits within one, from the top limb down.
  /// </summary>
  /// <param name="value">The value.</param>
  /// <param name="count">The number of bits, of which the lowest byte counts.</param>
  /// <param name="arithmetic">Whether the sign comes in rather than zeros.</param>
  /// <param name="width">The limb width.</param>
  public static ulong ShiftRightLimbs64(ulong value, byte count, bool arithmetic, byte width) {
    count = (byte)(count & 63);
    var mask = LimbMask(width);
    var fill = arithmetic && (IntrinsicLimb64(value, 64 - 1, 1) != 0) ? mask : (byte)0;
    var bits = (byte)(count & (byte)(width - 1));
    var whole = (byte)(count - bits);
    var rest = (byte)(64 - whole);
    ulong moved = 0;
    for (byte at = 0; at < 64; at = (byte)(at + width))
      moved = IntrinsicWithLimb64(moved, at, width, at < rest ? IntrinsicLimb64(value, (byte)(at + whole), width) : fill);
    if (bits == 0)
      return moved;

    ulong result = 0;
    var carry = (byte)((byte)(fill << (byte)(width - bits)) & mask);
    for (byte down = 0; down < 64; down = (byte)(down + width)) {
      var top = (byte)((byte)(64 - width) - down);
      var limb = IntrinsicLimb64(moved, top, width);
      result = IntrinsicWithLimb64(result, top, width, (byte)((byte)(limb >> bits) | carry));
      carry = (byte)((byte)(limb << (byte)(width - bits)) & mask);
    }

    return result;
  }

  /// <summary>An integer of 64 bits shifted to the right, zeros coming in; the count is taken modulo 64.</summary>
  /// <param name="value">The value.</param>
  /// <param name="count">The number of bits, of which the lowest byte counts.</param>
  /// <param name="width">The limb width.</param>
  public static ulong ShiftRightLogicalLimbs64(ulong value, byte count, byte width) => ShiftRightLimbs64(value, count, false, width);

  /// <summary>An integer of 64 bits read as signed shifted to the right, the sign coming in; the count is taken modulo 64.</summary>
  /// <param name="value">The value.</param>
  /// <param name="count">The number of bits, of which the lowest byte counts.</param>
  /// <param name="width">The limb width.</param>
  public static ulong ShiftRightArithmeticLimbs64(ulong value, byte count, byte width) => ShiftRightLimbs64(value, count, true, width);

  /// <summary>
  /// The product of two integers of 64 bits, wrapped around: the schoolbook product, each limb of the
  /// first times each of the second that reaches a limb of the result, the high limb of each partial
  /// product carried on.
  /// </summary>
  /// <param name="left">The first factor.</param>
  /// <param name="right">The second factor.</param>
  /// <param name="width">The limb width.</param>
  public static ulong MultiplyLimbs64(ulong left, ulong right, byte width) {
    var mask = LimbMask(width);
    ulong product = 0;
    for (byte i = 0; i < 64; i = (byte)(i + width)) {
      var a = IntrinsicLimb64(left, i, width);
      if (a == 0)
        continue;

      byte carry = 0;
      for (byte j = 0; (byte)(i + j) < 64; j = (byte)(j + width)) {
        var at = (byte)(i + j);
        var b = IntrinsicLimb64(right, j, width);
        var high = LimbProductHigh(a, b, width);
        var low = LimbProductLow(a, b, width);
        // low + the limb of the result + the carry, each sum's carry into the high limb, which cannot overflow.
        var limb = IntrinsicLimb64(product, at, width);
        if (low > (byte)(mask - limb))
          high = (byte)(high + 1);
        low = (byte)((byte)(low + limb) & mask);
        if (low > (byte)(mask - carry))
          high = (byte)(high + 1);
        low = (byte)((byte)(low + carry) & mask);
        product = IntrinsicWithLimb64(product, at, width, low);
        carry = high;
      }
    }

    return product;
  }

  /// <summary>
  /// The quotient or the remainder of two unsigned integers of 64 bits, bit by bit: the remainder takes
  /// in the next bit of the dividend and gives up the divisor where it holds it, a bit of the quotient.
  /// The remainder never holds more bits than the dividend above the bit taken in, so it stays within
  /// 64 bits.
  /// </summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <param name="remainder">Whether the remainder is wanted rather than the quotient.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="DivideByZeroException">The divisor is 0.</exception>
  public static ulong DivideLimbs64(ulong dividend, ulong divisor, bool remainder, byte width) {
    if (CompareLimbs64(divisor, 0, false, width) == 1)
      throw new DivideByZeroException("divide by zero");

    var mask = LimbMask(width);
    ulong quotient = 0;
    ulong rest = 0;
    byte bit = 64;
    while (bit > 0) {
      bit--;
      // The remainder shifted up by one, the bit of the dividend coming in.
      var carry = IntrinsicLimb64(dividend, bit, 1);
      for (byte at = 0; at < 64; at = (byte)(at + width)) {
        var limb = IntrinsicLimb64(rest, at, width);
        rest = IntrinsicWithLimb64(rest, at, width, (byte)((byte)((byte)(limb << 1) | carry) & mask));
        carry = (byte)(limb >> (byte)(width - 1));
      }

      if (CompareLimbs64(rest, divisor, false, width) != 0) {
        rest = SubtractLimbs64(rest, divisor, width);
        quotient = IntrinsicWithLimb64(quotient, bit, 1, 1);
      }
    }

    return remainder ? rest : quotient;
  }

  /// <summary>The quotient of two unsigned integers of 64 bits.</summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="DivideByZeroException">The divisor is 0.</exception>
  public static ulong DivideUnsignedLimbs64(ulong dividend, ulong divisor, byte width) => DivideLimbs64(dividend, divisor, false, width);

  /// <summary>The remainder of two unsigned integers of 64 bits.</summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="DivideByZeroException">The divisor is 0.</exception>
  public static ulong RemainderUnsignedLimbs64(ulong dividend, ulong divisor, byte width) => DivideLimbs64(dividend, divisor, true, width);

  /// <summary>The magnitude of a pattern of 64 bits read as signed, as an unsigned one: the smallest value is its own.</summary>
  /// <param name="value">The value.</param>
  /// <param name="width">The limb width.</param>
  public static ulong MagnitudeLimbs64(ulong value, byte width) => (IntrinsicLimb64(value, 64 - 1, 1) != 0) ? SubtractLimbs64(0, value, width) : value;

  /// <summary>Traps where a signed quotient of 64 bits leaves the type: the smallest value divided by -1.</summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The dividend is the smallest value and the divisor -1.</exception>
  public static void CheckQuotientLimbs64(ulong dividend, ulong divisor, byte width) {
    if (CompareLimbs64(divisor, 0xFFFFFFFFFFFFFFFFUL, false, width) == 1 && CompareLimbs64(dividend, 0x8000000000000000UL, false, width) == 1)
      throw new OverflowException("integer overflow");
  }

  /// <summary>The quotient of two signed integers of 64 bits, rounded towards zero.</summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="DivideByZeroException">The divisor is 0.</exception>
  /// <exception cref="OverflowException">The dividend is the smallest value and the divisor -1.</exception>
  public static ulong DivideSignedLimbs64(ulong dividend, ulong divisor, byte width) {
    var quotient = DivideLimbs64(MagnitudeLimbs64(dividend, width), MagnitudeLimbs64(divisor, width), false, width);
    CheckQuotientLimbs64(dividend, divisor, width);
    return (IntrinsicLimb64(dividend, 64 - 1, 1) != 0) != (IntrinsicLimb64(divisor, 64 - 1, 1) != 0) ? SubtractLimbs64(0, quotient, width) : quotient;
  }

  /// <summary>The remainder of two signed integers of 64 bits, which has the sign of the dividend.</summary>
  /// <param name="dividend">The dividend.</param>
  /// <param name="divisor">The divisor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="DivideByZeroException">The divisor is 0.</exception>
  /// <exception cref="OverflowException">The dividend is the smallest value and the divisor -1.</exception>
  public static ulong RemainderSignedLimbs64(ulong dividend, ulong divisor, byte width) {
    var rest = DivideLimbs64(MagnitudeLimbs64(dividend, width), MagnitudeLimbs64(divisor, width), true, width);
    CheckQuotientLimbs64(dividend, divisor, width);
    return (IntrinsicLimb64(dividend, 64 - 1, 1) != 0) ? SubtractLimbs64(0, rest, width) : rest;
  }

  /// <summary>The sum of two unsigned integers of 64 bits, which traps where it wraps: where it is less than a summand.</summary>
  /// <param name="left">The first summand.</param>
  /// <param name="right">The second summand.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The sum leaves the type.</exception>
  public static ulong AddCheckedUnsignedLimbs64(ulong left, ulong right, byte width) {
    var sum = AddLimbs64(left, right, width);
    if (CompareLimbs64(sum, left, false, width) == 0)
      throw new OverflowException("integer overflow");
    return sum;
  }

  /// <summary>The sum of two signed integers of 64 bits, which traps where it leaves the type: summands of one sign, a sum of the other.</summary>
  /// <param name="left">The first summand.</param>
  /// <param name="right">The second summand.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The sum leaves the type.</exception>
  public static ulong AddCheckedSignedLimbs64(ulong left, ulong right, byte width) {
    var sum = AddLimbs64(left, right, width);
    var negative = (IntrinsicLimb64(left, 64 - 1, 1) != 0);
    if (negative == (IntrinsicLimb64(right, 64 - 1, 1) != 0) && negative != (IntrinsicLimb64(sum, 64 - 1, 1) != 0))
      throw new OverflowException("integer overflow");
    return sum;
  }

  /// <summary>The difference of two unsigned integers of 64 bits, which traps where the subtrahend is the greater.</summary>
  /// <param name="left">The minuend.</param>
  /// <param name="right">The subtrahend.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The difference leaves the type.</exception>
  public static ulong SubtractCheckedUnsignedLimbs64(ulong left, ulong right, byte width) {
    if (CompareLimbs64(left, right, false, width) == 0)
      throw new OverflowException("integer overflow");
    return SubtractLimbs64(left, right, width);
  }

  /// <summary>The difference of two signed integers of 64 bits, which traps where it leaves the type: operands of two signs, a difference of the subtrahend's.</summary>
  /// <param name="left">The minuend.</param>
  /// <param name="right">The subtrahend.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The difference leaves the type.</exception>
  public static ulong SubtractCheckedSignedLimbs64(ulong left, ulong right, byte width) {
    var difference = SubtractLimbs64(left, right, width);
    var negative = (IntrinsicLimb64(left, 64 - 1, 1) != 0);
    if (negative != (IntrinsicLimb64(right, 64 - 1, 1) != 0) && negative != (IntrinsicLimb64(difference, 64 - 1, 1) != 0))
      throw new OverflowException("integer overflow");
    return difference;
  }

  /// <summary>The product of two unsigned integers of 64 bits, which traps where it wraps: where dividing it by a factor that is not 0 does not give the other.</summary>
  /// <param name="left">The first factor.</param>
  /// <param name="right">The second factor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The product leaves the type.</exception>
  public static ulong MultiplyCheckedUnsignedLimbs64(ulong left, ulong right, byte width) {
    var product = MultiplyLimbs64(left, right, width);
    if (CompareLimbs64(left, 0, false, width) != 1 && CompareLimbs64(DivideLimbs64(product, left, false, width), right, false, width) != 1)
      throw new OverflowException("integer overflow");
    return product;
  }

  /// <summary>
  /// The product of two signed integers of 64 bits, which traps where it leaves the type: the smallest
  /// value times -1, or a product that divided by a factor that is not 0 does not give the other.
  /// </summary>
  /// <param name="left">The first factor.</param>
  /// <param name="right">The second factor.</param>
  /// <param name="width">The limb width.</param>
  /// <exception cref="OverflowException">The product leaves the type.</exception>
  public static ulong MultiplyCheckedSignedLimbs64(ulong left, ulong right, byte width) {
    var product = MultiplyLimbs64(left, right, width);
    var leftMinusOne = CompareLimbs64(left, 0xFFFFFFFFFFFFFFFFUL, false, width) == 1;
    var rightMinusOne = CompareLimbs64(right, 0xFFFFFFFFFFFFFFFFUL, false, width) == 1;
    if ((leftMinusOne && CompareLimbs64(right, 0x8000000000000000UL, false, width) == 1) || (rightMinusOne && CompareLimbs64(left, 0x8000000000000000UL, false, width) == 1))
      throw new OverflowException("integer overflow");
    if (CompareLimbs64(left, 0, false, width) != 1 && CompareLimbs64(DivideSignedLimbs64(product, left, width), right, false, width) != 1)
      throw new OverflowException("integer overflow");
    return product;
  }

  /// <summary>
  /// A value of 64 bits sign-extended from a narrower width it was zero-extended from: where the top bit
  /// of that width is set, every limb above it is all ones. The width is a multiple of the limb width.
  /// </summary>
  /// <param name="value">The value, its bits above <paramref name="from"/> zero.</param>
  /// <param name="from">The width of the source, a multiple of the limb width below 64.</param>
  /// <param name="width">The limb width.</param>
  public static ulong SignExtendLimbs64(ulong value, byte from, byte width) {
    if (IntrinsicLimb64(value, (byte)(from - 1), 1) == 0)
      return value;

    var mask = LimbMask(width);
    var result = value;
    for (var at = from; at < 64; at = (byte)(at + width))
      result = IntrinsicWithLimb64(result, at, width, mask);
    return result;
  }

}
