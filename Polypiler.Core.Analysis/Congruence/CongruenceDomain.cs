using System.Globalization;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Congruence;

/// <summary>
/// The lattice of congruences, the cosets <c>r + mℤ</c> ordered by inclusion: join is the smallest coset that
/// holds both, <c>(gcd(m1, m2, |r1 − r2|), r1 mod g)</c>; meet their intersection by the Chinese remainder
/// theorem, <see cref="Congruence.Unreachable"/> when the residues are incompatible. An ascending chain
/// passes through divisors of a modulus, so it is finite and widening is the join.
/// </summary>
public sealed class CongruenceDomain : IFactDomain<Congruence> {

  private CongruenceDomain() { }

  /// <summary>The domain.</summary>
  public static CongruenceDomain Instance { get; } = new();

  /// <inheritdoc/>
  public string Name => "congruence";

  /// <inheritdoc/>
  public Congruence Unknown => Congruence.Unknown;

  /// <inheritdoc/>
  public Congruence Unreachable => Congruence.Unreachable;

  /// <inheritdoc/>
  public Congruence Join(Congruence left, Congruence right) {
    if (left.IsUnreachable)
      return right;
    if (right.IsUnreachable)
      return left;

    var g = BigInteger.GreatestCommonDivisor(BigInteger.GreatestCommonDivisor(left.Modulus, right.Modulus), left.Residue - right.Residue);
    return Congruence.Of(g, left.Residue);
  }

  /// <inheritdoc/>
  public Congruence Meet(Congruence left, Congruence right) {
    if (left.IsUnreachable || right.IsUnreachable)
      return Congruence.Unreachable;
    if (left.IsConstant)
      return right.Allows(left.Residue) ? left : Congruence.Unreachable;
    if (right.IsConstant)
      return left.Allows(right.Residue) ? right : Congruence.Unreachable;

    // x ≡ r1 (mod m1), x ≡ r2 (mod m2): solvable iff g = gcd(m1, m2) divides r2 − r1, then x = r1 + m1·t
    // with t ≡ ((r2 − r1) / g)·inv(m1 / g) (mod m2 / g), unique modulo lcm(m1, m2) = m1·m2 / g.
    var (m1, r1, m2, r2) = (left.Modulus, left.Residue, right.Modulus, right.Residue);
    var g = BigInteger.GreatestCommonDivisor(m1, m2);
    var difference = r2 - r1;
    if (!(difference % g).IsZero)
      return Congruence.Unreachable;

    var step = m2 / g;
    var t = step.IsOne ? BigInteger.Zero : Congruence.Of(step, difference / g * Inverse(m1 / g, step)).Residue;
    return Congruence.Of(m1 * step, r1 + m1 * t);
  }

  /// <inheritdoc/>
  public Congruence Widen(Congruence previous, Congruence next) => this.Join(previous, next);

  /// <inheritdoc/>
  public bool Implies(Congruence stronger, Congruence weaker) {
    if (stronger.IsUnreachable || weaker.IsUnknown)
      return true;
    if (weaker.IsUnreachable)
      return false;
    if (stronger.IsConstant)
      return weaker.Allows(stronger.Residue);
    if (weaker.IsConstant)
      return false;

    // r1 + m1·ℤ ⊆ r2 + m2·ℤ iff m2 divides m1 and r1 ≡ r2 (mod m2).
    return (stronger.Modulus % weaker.Modulus).IsZero && weaker.Allows(stronger.Residue);
  }

  /// <inheritdoc/>
  public bool Contains(Congruence fact, object value) {
    if (value is not IrConst constant || !constant.Type.IsInteger)
      return fact.IsUnknown;

    return fact.IsUnknown || fact.Allows(new BigInteger(constant.Value) & ((BigInteger.One << constant.Type.Bits) - 1));
  }

  /// <inheritdoc/>
  public string Describe(Congruence fact) => fact.IsUnreachable ? "unreachable" : fact.IsUnknown ? "unknown"
    : fact.IsConstant ? string.Create(CultureInfo.InvariantCulture, $"constant {fact.Residue}")
    : string.Create(CultureInfo.InvariantCulture, $"{fact.Residue} mod {fact.Modulus}");

  /// <summary>The inverse of a number modulo another, the two coprime, by the extended Euclidean algorithm.</summary>
  private static BigInteger Inverse(BigInteger value, BigInteger modulus) {
    var (oldR, r) = (Congruence.Of(modulus, value).Residue, modulus);
    var (oldS, s) = (BigInteger.One, BigInteger.Zero);
    while (!r.IsZero) {
      var quotient = oldR / r;
      (oldR, r) = (r, oldR - quotient * r);
      (oldS, s) = (s, oldS - quotient * s);
    }

    return oldS;
  }

}
