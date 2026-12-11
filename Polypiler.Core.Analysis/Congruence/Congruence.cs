using System;
using System.Numerics;

namespace Polypiler.Core.Analysis.Congruence;

/// <summary>
/// The fact of the congruence domain (#84): the value, read as an unsigned integer of its width, satisfies
/// <c>v ≡ Residue (mod Modulus)</c>. <see cref="Modulus"/> 1 is <see cref="Unknown"/>, every value; 0 means
/// <c>v = Residue</c> exactly; otherwise <c>0 ≤ Residue &lt; Modulus</c>. <see cref="Unreachable"/>, the one
/// fact with a negative modulus, is the fact of a point no execution reaches. Domain after Granger, "Static
/// analysis of arithmetical congruences", International Journal of Computer Mathematics 30 (1989).
/// </summary>
/// <param name="Modulus">The modulus: 0 for a constant, 1 for no information, −1 for no value.</param>
/// <param name="Residue">The residue modulo <see cref="Modulus"/>, or the constant.</param>
public readonly record struct Congruence(BigInteger Modulus, BigInteger Residue) : IFact<Congruence> {

  /// <summary>Every value.</summary>
  public static Congruence Unknown { get; } = new(BigInteger.One, BigInteger.Zero);

  /// <summary>No value: no execution reaches the point.</summary>
  public static Congruence Unreachable { get; } = new(BigInteger.MinusOne, BigInteger.Zero);

  /// <inheritdoc/>
  public static IFactDomain<Congruence> Domain => CongruenceDomain.Instance;

  /// <summary>The fact <c>v ≡ residue (mod modulus)</c>, normalized: the residue reduced into <c>[0, modulus)</c>.</summary>
  /// <param name="modulus">The modulus, 0 for a constant.</param>
  /// <param name="residue">The residue, any integer; for modulus 0 the constant itself.</param>
  /// <returns>The fact.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="modulus"/> is negative.</exception>
  public static Congruence Of(BigInteger modulus, BigInteger residue) {
    if (modulus.Sign < 0)
      throw new ArgumentOutOfRangeException(nameof(modulus), modulus, "A modulus is not negative.");

    if (modulus.IsZero)
      return new(modulus, residue);

    var reduced = BigInteger.Remainder(residue, modulus);
    return new(modulus, reduced.Sign < 0 ? reduced + modulus : reduced);
  }

  /// <summary>The fact of exactly one value.</summary>
  /// <param name="value">The value.</param>
  /// <returns><c>(0, value)</c>.</returns>
  public static Congruence Constant(BigInteger value) => new(BigInteger.Zero, value);

  /// <summary>Whether the fact claims nothing.</summary>
  public bool IsUnknown => this.Modulus.IsOne;

  /// <summary>Whether no execution reaches the point.</summary>
  public bool IsUnreachable => this.Modulus.Sign < 0;

  /// <summary>Whether the value is exactly <see cref="Residue"/>.</summary>
  public bool IsConstant => this.Modulus.IsZero;

  /// <summary>Whether every value the fact allows is a multiple of a number.</summary>
  /// <param name="k">The number, at least 1.</param>
  /// <returns><see langword="true"/> when it is; always for <see cref="Unreachable"/>.</returns>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="k"/> is less than 1.</exception>
  public bool IsMultipleOf(BigInteger k) {
    if (k.Sign <= 0)
      throw new ArgumentOutOfRangeException(nameof(k), k, "A multiple is of a positive number.");

    return this.IsUnreachable || ((this.Modulus % k).IsZero && (this.Residue % k).IsZero);
  }

  /// <summary>Whether a value - already read as unsigned - is one the fact allows.</summary>
  /// <param name="value">The value.</param>
  /// <returns><see langword="false"/> when it is not, and always for <see cref="Unreachable"/>.</returns>
  public bool Allows(BigInteger value) => !this.IsUnreachable && (this.IsConstant ? value == this.Residue : Of(this.Modulus, value).Residue == this.Residue);

  /// <inheritdoc/>
  public override string ToString() => CongruenceDomain.Instance.Describe(this);

}
