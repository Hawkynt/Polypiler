using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Relational;

/// <summary>How the bits of an integer are read as a mathematical integer.</summary>
public enum Signedness {

  /// <summary>As an unsigned number, <c>0 … 2^w − 1</c>.</summary>
  Unsigned,

  /// <summary>As a two's complement number, <c>−2^(w−1) … 2^(w−1) − 1</c>.</summary>
  Signed

}

/// <summary>
/// A difference constraint (#349): <c>value(X) − value(Y) ≤ C</c> on mathematical integers, both values
/// read in <see cref="View"/>. <see cref="X"/> is the
/// value the fact is about.
/// </summary>
/// <param name="X">The value bounded.</param>
/// <param name="Y">The value it is bounded against: a variable, a conversion of one, or an expression of variables taken whole.</param>
/// <param name="C">The largest difference.</param>
/// <param name="View">How both values are read.</param>
public readonly record struct DifferenceBound(IrExpr X, IrExpr Y, BigInteger C, Signedness View) {

  /// <inheritdoc/>
  public override string ToString()
    => string.Create(CultureInfo.InvariantCulture, $"{RelationalDomain.Spell(this.X)} - {RelationalDomain.Spell(this.Y)} <= {this.C} ({(this.View == Signedness.Signed ? "signed" : "unsigned")})");

}

/// <summary>
/// The fact of the relational domain about one value at a point: every difference bound between it and a
/// variable that the bounded closure derives. A single observed value refutes none of them, so
/// <see cref="IFactDomain{TFact}.Contains"/> refuses only <see cref="Unreachable"/>; the tests check the
/// bounds on the observed values of both sides.
/// </summary>
/// <param name="Bounds">The bounds, at most one per variable and view.</param>
/// <param name="IsUnreachable">Whether no execution reaches the point.</param>
public readonly record struct RelationalFact(IReadOnlyList<DifferenceBound> Bounds, bool IsUnreachable) : IFact<RelationalFact> {

  /// <summary>No bound.</summary>
  public static RelationalFact Unknown { get; } = new([], false);

  /// <summary>No value: no execution reaches the point.</summary>
  public static RelationalFact Unreachable { get; } = new([], true);

  /// <inheritdoc/>
  public static IFactDomain<RelationalFact> Domain => RelationalDomain.Instance;

  /// <summary>Whether the fact bounds nothing.</summary>
  public bool IsUnknown => !this.IsUnreachable && this.Bounds.Count == 0;

  /// <summary>The bound against a variable in a view.</summary>
  /// <param name="y">The variable.</param>
  /// <param name="view">The view.</param>
  /// <returns>The largest difference; <see langword="null"/> when none is known.</returns>
  public BigInteger? Against(IrExpr y, Signedness view) {
    foreach (var bound in this.Bounds ?? [])
      if (bound.Y == y && bound.View == view)
        return bound.C;

    return null;
  }

  /// <summary>Whether two facts bound the same differences equally.</summary>
  /// <param name="other">The other fact.</param>
  /// <returns><see langword="true"/> when they do.</returns>
  public bool Equals(RelationalFact other) => this.IsUnreachable == other.IsUnreachable
    && (this.Bounds ?? []).Count == (other.Bounds ?? []).Count
    && (this.Bounds ?? []).All(bound => other.Against(bound.Y, bound.View) == bound.C);

  /// <inheritdoc/>
  public override int GetHashCode() => HashCode.Combine(this.IsUnreachable, (this.Bounds ?? []).Count);

  /// <inheritdoc/>
  public override string ToString() => RelationalDomain.Instance.Describe(this);

}

/// <summary>The lattice of difference bounds of one value: join keeps the bounds both facts have, at the larger difference; meet keeps all, at the smaller.</summary>
public sealed class RelationalDomain : IFactDomain<RelationalFact> {

  private RelationalDomain() { }

  /// <summary>The domain.</summary>
  public static RelationalDomain Instance { get; } = new();

  /// <inheritdoc/>
  public string Name => "relational";

  /// <inheritdoc/>
  public RelationalFact Unknown => RelationalFact.Unknown;

  /// <inheritdoc/>
  public RelationalFact Unreachable => RelationalFact.Unreachable;

  /// <inheritdoc/>
  public RelationalFact Join(RelationalFact left, RelationalFact right) {
    if (left.IsUnreachable)
      return right;
    if (right.IsUnreachable)
      return left;

    return new([.. left.Bounds.Where(bound => right.Against(bound.Y, bound.View) is not null)
      .Select(bound => bound with { C = BigInteger.Max(bound.C, right.Against(bound.Y, bound.View)!.Value) })], false);
  }

  /// <inheritdoc/>
  public RelationalFact Meet(RelationalFact left, RelationalFact right) {
    if (left.IsUnreachable || right.IsUnreachable)
      return RelationalFact.Unreachable;

    var bounds = left.Bounds.Select(bound => right.Against(bound.Y, bound.View) is { } other ? bound with { C = BigInteger.Min(bound.C, other) } : bound).ToList();
    bounds.AddRange(right.Bounds.Where(bound => left.Against(bound.Y, bound.View) is null));
    return new(bounds, false);
  }

  /// <inheritdoc/>
  public RelationalFact Widen(RelationalFact previous, RelationalFact next) => this.Join(previous, next);

  /// <inheritdoc/>
  public bool Implies(RelationalFact stronger, RelationalFact weaker) {
    if (stronger.IsUnreachable)
      return true;
    if (weaker.IsUnreachable)
      return false;

    return weaker.Bounds.All(bound => stronger.Against(bound.Y, bound.View) is { } c && c <= bound.C);
  }

  /// <inheritdoc/>
  public bool Contains(RelationalFact fact, object value) => !fact.IsUnreachable;

  /// <inheritdoc/>
  public string Describe(RelationalFact fact) => fact.IsUnreachable ? "unreachable" : fact.IsUnknown ? "unknown"
    : string.Join("; ", fact.Bounds.Select(bound => bound.ToString()).Order(StringComparer.Ordinal));

  /// <summary>A value in words for a bound: a variable by its name, anything else by its kind.</summary>
  internal static string Spell(IrExpr value) => value switch {
    IrLocalRef reference => reference.Local.Name,
    IrConvert { Operand: IrLocalRef reference } conversion => $"({conversion.Type}) {reference.Local.Name}",
    _ => value.GetType().Name
  };

}
