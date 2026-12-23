using System;
using System.Globalization;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.FloatDomain;

/// <summary>
/// The lattice of <see cref="FloatFact"/>: join is the union of the classes, the hull of the intervals
/// and both integral; meet the intersection of the classes and of the intervals and either integral.
/// The classes are finite; widening drops a bound that moved, so a loop settles.
/// </summary>
public sealed class FloatDomain : IFactDomain<FloatFact> {

  private FloatDomain() { }

  /// <summary>The domain.</summary>
  public static FloatDomain Instance { get; } = new();

  /// <inheritdoc/>
  public string Name => "float-domain";

  /// <inheritdoc/>
  public FloatFact Unknown => FloatFact.Unknown;

  /// <inheritdoc/>
  public FloatFact Unreachable => FloatFact.Unreachable;

  /// <inheritdoc/>
  public FloatFact Join(FloatFact left, FloatFact right) {
    if (!left.HasNumbers)
      return FloatFact.Of(left.Classes | right.Classes, right.Min, right.Max, right.Integral);
    if (!right.HasNumbers)
      return FloatFact.Of(left.Classes | right.Classes, left.Min, left.Max, left.Integral);

    return FloatFact.Of(left.Classes | right.Classes, Math.Min(left.Low, right.Low), Math.Max(left.High, right.High), left.Integral && right.Integral);
  }

  /// <inheritdoc/>
  public FloatFact Meet(FloatFact left, FloatFact right)
    => FloatFact.Of(left.Classes & right.Classes, Math.Max(left.Low, right.Low), Math.Min(left.High, right.High), left.Integral || right.Integral);

  /// <inheritdoc/>
  public FloatFact Widen(FloatFact previous, FloatFact next) {
    var joined = this.Join(previous, next);
    if (!previous.HasNumbers || !joined.HasNumbers)
      return joined;

    return FloatFact.Of(joined.Classes, joined.Low < previous.Low ? null : joined.Min, joined.High > previous.High ? null : joined.Max, joined.Integral);
  }

  /// <inheritdoc/>
  public bool Implies(FloatFact stronger, FloatFact weaker) {
    if ((stronger.Classes & ~weaker.Classes) != 0)
      return false;
    if (!stronger.HasNumbers)
      return true;

    return stronger.Low >= weaker.Low && stronger.High <= weaker.High && (!weaker.Integral || stronger.Integral);
  }

  /// <inheritdoc/>
  public bool Contains(FloatFact fact, object value)
    => value is IrConst constant && constant.Type.Representation.IsFloat ? fact.Allows(constant) : fact.IsUnknown;

  /// <inheritdoc/>
  public string Describe(FloatFact fact) {
    if (fact.IsUnreachable)
      return "unreachable";
    if (fact.IsUnknown)
      return "unknown";

    var text = fact.Classes.ToString().Replace(", ", "|", StringComparison.Ordinal);
    if (fact.Min is not null || fact.Max is not null)
      text += string.Create(CultureInfo.InvariantCulture, $" in [{Bound(fact.Low)}, {Bound(fact.High)}]");

    return fact.Integral ? text + " integral" : text;
  }

  private static string Bound(double value) => value.ToString("R", CultureInfo.InvariantCulture);

}
