using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.KnownBits;

/// <summary>
/// The lattice of known bits: join keeps a bit only where both facts know it with the same value, meet
/// unions what they know and is <see cref="KnownBits.Unreachable"/> where they contradict. A value of
/// <c>w</c> bits climbs at most <c>2·w</c> steps from Unreachable to Unknown, so widening is the join.
/// A join that knows no bit is <see cref="KnownBits.Unknown"/>, whatever the width.
/// </summary>
public sealed class KnownBitsDomain : IFactDomain<KnownBits> {

  private KnownBitsDomain() { }

  /// <summary>The domain.</summary>
  public static KnownBitsDomain Instance { get; } = new();

  /// <inheritdoc/>
  public string Name => "known-bits";

  /// <inheritdoc/>
  public KnownBits Unknown => KnownBits.Unknown;

  /// <inheritdoc/>
  public KnownBits Unreachable => KnownBits.Unreachable;

  /// <inheritdoc/>
  public KnownBits Join(KnownBits left, KnownBits right) {
    if (left.IsUnreachable)
      return right;
    if (right.IsUnreachable)
      return left;
    if (left.IsUnknown || right.IsUnknown || left.Width != right.Width)
      return KnownBits.Unknown;

    var joined = new KnownBits(left.Width, left.Zeros & right.Zeros, left.Ones & right.Ones);
    return joined.IsUnknown ? KnownBits.Unknown : joined;
  }

  /// <inheritdoc/>
  /// <remarks>Two facts of different widths speak of no common value; the meet keeps the left one, which is still true.</remarks>
  public KnownBits Meet(KnownBits left, KnownBits right) {
    if (left.IsUnreachable || right.IsUnreachable)
      return KnownBits.Unreachable;
    if (right.IsUnknown)
      return left;
    if (left.IsUnknown)
      return right;
    if (left.Width != right.Width)
      return left;

    var met = new KnownBits(left.Width, left.Zeros | right.Zeros, left.Ones | right.Ones);
    return met.IsUnreachable ? KnownBits.Unreachable : met;
  }

  /// <inheritdoc/>
  public KnownBits Widen(KnownBits previous, KnownBits next) => this.Join(previous, next);

  /// <inheritdoc/>
  public bool Implies(KnownBits stronger, KnownBits weaker) {
    if (stronger.IsUnreachable || weaker.IsUnknown)
      return true;
    if (weaker.IsUnreachable || stronger.IsUnknown || stronger.Width != weaker.Width)
      return false;

    return (weaker.Zeros & ~stronger.Zeros).IsZero && (weaker.Ones & ~stronger.Ones).IsZero;
  }

  /// <inheritdoc/>
  public bool Contains(KnownBits fact, object value) => value is IrConst constant ? fact.IsUnknown || fact.Allows(constant.Value) : fact.IsUnknown;

  /// <inheritdoc/>
  public string Describe(KnownBits fact) => fact.IsUnreachable ? "unreachable" : fact.IsUnknown ? "unknown"
    : $"zeros {Hex(fact.Zeros, fact.Width)} ones {Hex(fact.Ones, fact.Width)}";

  /// <summary>A mask as <c>0x</c> and one hexadecimal digit per four bits of the width, such as <c>0x0000000F</c>.</summary>
  /// <param name="bits">The mask.</param>
  /// <param name="width">The width.</param>
  /// <returns>The text.</returns>
  public static string Hex(BigInteger bits, int width) {
    var digits = (width + 3) / 4;
    var text = bits.ToString("X", System.Globalization.CultureInfo.InvariantCulture).TrimStart('0');
    return "0x" + text.PadLeft(digits, '0');
  }

}
