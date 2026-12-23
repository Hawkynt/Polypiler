using Polypiler.Core.Analysis.KnownBits;

namespace Polypiler.Core.Analysis.Demanded;

/// <summary>
/// The lattice of demanded bits: join is the union of the masks, meet their intersection; <see cref="Unknown"/>
/// demands every bit, <see cref="Unreachable"/> none. A mask of <c>w</c> bits grows at most <c>w</c> times,
/// so widening is the join.
/// </summary>
public sealed class DemandedBitsDomain : IFactDomain<DemandedBits> {

  private DemandedBitsDomain() { }

  /// <summary>The domain.</summary>
  public static DemandedBitsDomain Instance { get; } = new();

  /// <inheritdoc/>
  public string Name => "demanded-bits";

  /// <inheritdoc/>
  public DemandedBits Unknown => DemandedBits.Unknown;

  /// <inheritdoc/>
  public DemandedBits Unreachable => DemandedBits.Unreachable;

  /// <inheritdoc/>
  public DemandedBits Join(DemandedBits left, DemandedBits right) {
    if (left.Width == 0 || right.Width == 0)
      return left.Width == 0 && left.IsNone ? right : right.Width == 0 && right.IsNone ? left : DemandedBits.Unknown;

    return left.Width != right.Width ? DemandedBits.Unknown : new(left.Width, left.Mask | right.Mask);
  }

  /// <inheritdoc/>
  public DemandedBits Meet(DemandedBits left, DemandedBits right) {
    if (left.Width == 0 || right.Width == 0)
      return left.Width == 0 && left.IsAll ? right : right.Width == 0 && right.IsAll ? left : DemandedBits.Unreachable;

    return left.Width != right.Width ? left : new(left.Width, left.Mask & right.Mask);
  }

  /// <inheritdoc/>
  public DemandedBits Widen(DemandedBits previous, DemandedBits next) => this.Join(previous, next);

  /// <inheritdoc/>
  public bool Implies(DemandedBits stronger, DemandedBits weaker) {
    if (stronger.IsNone || weaker.Width == 0 && weaker.IsAll)
      return true;
    if (stronger.Width == 0 || weaker.Width == 0 || stronger.Width != weaker.Width)
      return false;

    return (stronger.Mask & ~weaker.Mask).IsZero;
  }

  /// <inheritdoc/>
  /// <remarks>Demanded bits restrict no value: any value may flow; what they claim is that the others' bits do not matter.</remarks>
  public bool Contains(DemandedBits fact, object value) => true;

  /// <inheritdoc/>
  public string Describe(DemandedBits fact) => fact.Width == 0 ? fact.IsAll ? "unknown" : "none" : $"demanded {KnownBitsDomain.Hex(fact.Mask, fact.Width)}";

}
