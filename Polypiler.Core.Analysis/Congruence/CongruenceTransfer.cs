using System;
using System.Numerics;

namespace Polypiler.Core.Analysis.Congruence;

/// <summary>
/// The transfer functions of the congruence domain (#84). <see cref="Add"/>, <see cref="Subtract"/>,
/// <see cref="Multiply"/> and <see cref="ShiftLeft"/> give the mathematical result, valid while the operation
/// does not wrap; <see cref="Wrap"/> then keeps what survives arithmetic modulo <c>2^w</c> - a congruence modulo
/// a power of two survives wrapping, any other does not. Signed division and remainder are not modelled.
/// </summary>
public static class CongruenceTransfer {

  /// <summary>A constant of a width: its bits read as unsigned.</summary>
  /// <param name="width">The width, at least 1.</param>
  /// <param name="value">The value; a negative one stands for its two's complement.</param>
  /// <returns>The fact <c>(0, value mod 2^width)</c>.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is less than 1.</exception>
  public static Congruence Constant(int width, BigInteger value) {
    ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
    return Congruence.Constant(value & Mask(width));
  }

  /// <summary>What survives the reduction of a mathematical result modulo <c>2^width</c>: the modulus becomes <c>gcd(m, 2^width)</c>; a modulus of <c>2^width</c> leaves one value, a constant.</summary>
  /// <param name="fact">The fact of the mathematical result.</param>
  /// <param name="width">The width, at least 1.</param>
  /// <returns>The fact of the wrapped result.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is less than 1.</exception>
  public static Congruence Wrap(Congruence fact, int width) {
    ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
    if (fact.IsUnreachable)
      return fact;

    var power = BigInteger.One << width;
    var modulus = BigInteger.GreatestCommonDivisor(fact.Modulus, power);
    return modulus == power ? Congruence.Constant(Congruence.Of(power, fact.Residue).Residue) : Congruence.Of(modulus, fact.Residue);
  }

  /// <summary>A sum: <c>(gcd(m1, m2), r1 + r2)</c>.</summary>
  /// <param name="left">One operand.</param>
  /// <param name="right">The other operand.</param>
  /// <returns>The fact of the mathematical sum.</returns>
  public static Congruence Add(Congruence left, Congruence right) => Combine(left, right, BigInteger.GreatestCommonDivisor(left.Modulus, right.Modulus), left.Residue + right.Residue);

  /// <summary>A difference: <c>(gcd(m1, m2), r1 − r2)</c>.</summary>
  /// <param name="left">The minuend.</param>
  /// <param name="right">The subtrahend.</param>
  /// <returns>The fact of the mathematical difference.</returns>
  public static Congruence Subtract(Congruence left, Congruence right) => Combine(left, right, BigInteger.GreatestCommonDivisor(left.Modulus, right.Modulus), left.Residue - right.Residue);

  /// <summary>A product: <c>(gcd(m1·m2, m1·r2, m2·r1), r1·r2)</c>.</summary>
  /// <param name="left">One operand.</param>
  /// <param name="right">The other operand.</param>
  /// <returns>The fact of the mathematical product.</returns>
  public static Congruence Multiply(Congruence left, Congruence right) {
    var (m1, r1, m2, r2) = (left.Modulus, left.Residue, right.Modulus, right.Residue);
    var modulus = BigInteger.GreatestCommonDivisor(BigInteger.GreatestCommonDivisor(m1 * m2, m1 * r2), m2 * r1);
    return Combine(left, right, modulus, r1 * r2);
  }

  /// <summary>A shift left by a constant count: the product with <c>2^count</c>.</summary>
  /// <param name="value">The value shifted.</param>
  /// <param name="count">The count, not negative.</param>
  /// <returns>The fact of the mathematical product.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
  public static Congruence ShiftLeft(Congruence value, int count) {
    ArgumentOutOfRangeException.ThrowIfNegative(count);
    return Multiply(value, Congruence.Constant(BigInteger.One << count));
  }

  /// <summary>A bitwise and with a constant: a constant whose low <c>k</c> bits are 0 leaves a multiple of <c>2^k</c>.</summary>
  /// <param name="width">The width, at least 1.</param>
  /// <param name="mask">The constant.</param>
  /// <returns><c>(2^k, 0)</c>; the constant 0 for a mask without a bit in the width; Unknown for an odd mask.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is less than 1.</exception>
  public static Congruence AndConstant(int width, BigInteger mask) {
    ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
    var bits = mask & Mask(width);
    if (bits.IsZero)
      return Congruence.Constant(BigInteger.Zero);

    var zeros = 0;
    while ((bits >> zeros).IsEven)
      ++zeros;

    return Congruence.Of(BigInteger.One << zeros, BigInteger.Zero);
  }

  /// <summary>An unsigned remainder by a positive constant: the constant <c>r mod c</c> when <c>c</c> divides the modulus.</summary>
  /// <param name="value">The dividend.</param>
  /// <param name="divisor">The divisor, positive.</param>
  /// <returns>The fact of the remainder; Unknown when the divisor does not divide the modulus.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="divisor"/> is not positive.</exception>
  public static Congruence UnsignedRemainder(Congruence value, BigInteger divisor) {
    if (divisor.Sign <= 0)
      throw new ArgumentOutOfRangeException(nameof(divisor), divisor, "A remainder is by a positive divisor.");

    if (value.IsUnreachable)
      return value;

    return value.IsConstant || (value.Modulus % divisor).IsZero ? Congruence.Constant(Congruence.Of(divisor, value.Residue).Residue) : Congruence.Unknown;
  }

  /// <summary>The bits <c>0 … width−1</c> set.</summary>
  private static BigInteger Mask(int width) => (BigInteger.One << width) - 1;

  private static Congruence Combine(Congruence left, Congruence right, BigInteger modulus, BigInteger residue)
    => left.IsUnreachable || right.IsUnreachable ? Congruence.Unreachable : Congruence.Of(modulus, residue);

}
