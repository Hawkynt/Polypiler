using System;
using System.Numerics;

namespace Polypiler.Core.Analysis.Demanded;

/// <summary>
/// The fact of the demanded-bits domain (#85): of a value of <see cref="Width"/> bits, the bits some user
/// may observe (<see cref="Mask"/>). Changing a bit outside the mask never changes what the function does.
/// <see cref="Unknown"/>, of any width, demands every bit; <see cref="Unreachable"/>, the bottom, demands
/// none. The fact is the same at every point of the function. Converted from the rule of PB-Compiler's
/// <c>DemandedBits</c> pass (see <c>THIRD-PARTY-NOTICE.PB-Compiler.txt</c>).
/// </summary>
/// <param name="Width">The number of bits of the value; 0 for <see cref="Unknown"/> and <see cref="Unreachable"/>.</param>
/// <param name="Mask">The demanded bits; −1 for <see cref="Unknown"/>.</param>
public readonly record struct DemandedBits(int Width, BigInteger Mask) : IFact<DemandedBits> {

  /// <summary>Every bit demanded, of a value of any width.</summary>
  public static DemandedBits Unknown { get; } = new(0, BigInteger.MinusOne);

  /// <summary>No bit demanded, of a value of any width: the bottom of the lattice.</summary>
  public static DemandedBits Unreachable { get; } = new(0, BigInteger.Zero);

  /// <inheritdoc/>
  public static IFactDomain<DemandedBits> Domain => DemandedBitsDomain.Instance;

  /// <summary>Every bit of a width demanded.</summary>
  /// <param name="width">The width, at least 1.</param>
  /// <returns>The fact.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is less than 1.</exception>
  public static DemandedBits All(int width) {
    ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
    return new(width, Full(width));
  }

  /// <summary>Some bits of a width demanded.</summary>
  /// <param name="width">The width, at least 1.</param>
  /// <param name="mask">The bits; those at or above the width are dropped.</param>
  /// <returns>The fact.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is less than 1.</exception>
  public static DemandedBits Of(int width, BigInteger mask) {
    ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
    return new(width, mask & Full(width));
  }

  /// <summary>The bits <c>0 … width−1</c> set.</summary>
  /// <param name="width">The width.</param>
  /// <returns>The mask; 0 for a width of 0 or less.</returns>
  public static BigInteger Full(int width) => width <= 0 ? BigInteger.Zero : (BigInteger.One << width) - 1;

  /// <summary>Whether every bit is demanded.</summary>
  public bool IsAll => this.Width == 0 ? this.Mask.Sign < 0 : this.Mask == Full(this.Width);

  /// <summary>Whether no bit is demanded.</summary>
  public bool IsNone => this.Mask.IsZero;

  /// <summary>The highest demanded bit; −1 when none is, <see cref="int.MaxValue"/> for <see cref="Unknown"/>, which has no width.</summary>
  public int HighestDemandedBit => this.IsNone ? -1 : this.Mask.Sign < 0 ? int.MaxValue : (int)(this.Mask.GetBitLength() - 1);

  /// <inheritdoc/>
  public override string ToString() => DemandedBitsDomain.Instance.Describe(this);

}
