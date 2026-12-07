using System;
using System.Numerics;

namespace Polypiler.Core.Analysis.KnownBits;

/// <summary>
/// The fact of the known-bits domain: of a value of <see cref="Width"/> bits, the bits known to be 0
/// (<see cref="Zeros"/>) and those known to be 1 (<see cref="Ones"/>), the bits of a signed value being
/// those of its two's complement. The two masks are disjoint; <see cref="Unknown"/> knows no bit of a
/// value of any width, and <see cref="Unreachable"/>, the one fact whose masks overlap, is the fact of a
/// point no execution reaches. A truth value has one bit. Converted from PB-Compiler's
/// <c>IrKnownBitsAnalysis.KnownBits</c> to any width (see <c>THIRD-PARTY-NOTICE.PB-Compiler.txt</c>).
/// </summary>
/// <param name="Width">The number of bits of the value; 0 for <see cref="Unknown"/> and <see cref="Unreachable"/>.</param>
/// <param name="Zeros">The bits known to be 0.</param>
/// <param name="Ones">The bits known to be 1.</param>
public readonly record struct KnownBits(int Width, BigInteger Zeros, BigInteger Ones) : IFact<KnownBits> {

  /// <summary>No bit known, of a value of any width.</summary>
  public static KnownBits Unknown { get; } = new(0, BigInteger.Zero, BigInteger.Zero);

  /// <summary>No value: no execution reaches the point.</summary>
  public static KnownBits Unreachable { get; } = new(0, BigInteger.One, BigInteger.One);

  /// <inheritdoc/>
  public static IFactDomain<KnownBits> Domain => KnownBitsDomain.Instance;

  /// <summary>No bit known of a value of a width.</summary>
  /// <param name="width">The width, at least 1.</param>
  /// <returns>The fact.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is less than 1.</exception>
  public static KnownBits None(int width) {
    ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
    return new(width, BigInteger.Zero, BigInteger.Zero);
  }

  /// <summary>Every bit of a value known: the value modulo 2^width.</summary>
  /// <param name="width">The width, at least 1.</param>
  /// <param name="value">The value; a negative one stands for its two's complement.</param>
  /// <returns>The fact.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is less than 1.</exception>
  public static KnownBits Constant(int width, BigInteger value) {
    ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
    var mask = Mask(width);
    var bits = value & mask;
    return new(width, ~bits & mask, bits);
  }

  /// <summary>The bits <c>0 … width−1</c> set.</summary>
  /// <param name="width">The width.</param>
  /// <returns>The mask; 0 for a width of 0 or less.</returns>
  public static BigInteger Mask(int width) => width <= 0 ? BigInteger.Zero : (BigInteger.One << width) - 1;

  /// <summary>Whether the fact is <see cref="Unreachable"/>: some bit would be both 0 and 1.</summary>
  public bool IsUnreachable => !(this.Zeros & this.Ones).IsZero;

  /// <summary>Whether no bit is known, at whatever width.</summary>
  public bool IsUnknown => this.Zeros.IsZero && this.Ones.IsZero;

  /// <summary>Whether every bit of the value is known.</summary>
  public bool IsConstant => this.Width > 0 && !this.IsUnreachable && (this.Zeros | this.Ones) == Mask(this.Width);

  /// <summary>The bits that are known, 0 or 1.</summary>
  public BigInteger Known => this.Zeros | this.Ones;

  /// <summary>The largest value the bits allow, read as unsigned: every bit not known 0 set.</summary>
  public BigInteger MaxValue => ~this.Zeros & Mask(this.Width);

  /// <summary>The smallest value the bits allow, read as unsigned: the bits known 1.</summary>
  public BigInteger MinValue => this.Ones;

  /// <summary>The number of low bits known to be 0.</summary>
  public int CountMinTrailingZeros {
    get {
      var count = 0;
      while (count < this.Width && !(this.Zeros >> count).IsEven)
        ++count;
      return count;
    }
  }

  /// <summary>The number of high bits known to be 0.</summary>
  public int CountMinLeadingZeros {
    get {
      var count = 0;
      while (count < this.Width && !(this.Zeros >> (this.Width - 1 - count)).IsEven)
        ++count;
      return count;
    }
  }

  /// <summary>The number of high bits known to be 1.</summary>
  public int CountMinLeadingOnes {
    get {
      var count = 0;
      while (count < this.Width && !(this.Ones >> (this.Width - 1 - count)).IsEven)
        ++count;
      return count;
    }
  }

  /// <summary>Whether every bit of a mask, within the width, is known to be 0.</summary>
  /// <param name="mask">The bits.</param>
  /// <returns><see langword="true"/> when they are; always for an unreachable point.</returns>
  public bool AreZero(BigInteger mask) => this.IsUnreachable || (this.Zeros & (mask & Mask(this.Width))) == (mask & Mask(this.Width));

  /// <summary>Whether every bit of a mask, within the width, is known to be 1.</summary>
  /// <param name="mask">The bits.</param>
  /// <returns><see langword="true"/> when they are; always for an unreachable point.</returns>
  public bool AreOne(BigInteger mask) => this.IsUnreachable || (this.Ones & (mask & Mask(this.Width))) == (mask & Mask(this.Width));

  /// <summary>Whether a value, taken modulo 2^width, has every known bit.</summary>
  /// <param name="value">The value; a negative one stands for its two's complement.</param>
  /// <returns><see langword="false"/> when a known bit contradicts it, and always for <see cref="Unreachable"/>.</returns>
  public bool Allows(BigInteger value) {
    if (this.IsUnreachable)
      return false;

    var bits = value & Mask(this.Width);
    return (bits & this.Zeros).IsZero && (bits & this.Ones) == this.Ones;
  }

  /// <inheritdoc/>
  public override string ToString() => KnownBitsDomain.Instance.Describe(this);

}
