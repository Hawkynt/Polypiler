using System.Collections.Generic;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Relational;

/// <summary>
/// The difference constraints valid at one point and what follows from them (#349): <c>x − y ≤ a</c> and
/// <c>y − z ≤ b</c> give <c>x − z ≤ a + b</c>, through at most <see cref="MaxIntermediates"/> intermediate
/// variables, after Miné, "A new numerical abstract domain based on difference-bound matrices" (PADO 2001),
/// restricted to bounded paths. A variable keeps its first <see cref="MaxPerValue"/> constraints; later
/// ones are dropped, never weakened. A variable read in one view and the same variable read in the other
/// are two different values.
/// </summary>
public sealed class ConstraintClosure {

  /// <summary>The most intermediate values a derivation passes through.</summary>
  public const int MaxIntermediates = 2;

  /// <summary>The most constraints kept per value, as the left side.</summary>
  public const int MaxPerValue = 16;

  private readonly Dictionary<(IrExpr, Signedness), List<(IrExpr Y, BigInteger C)>> _edges = [];

  /// <summary>The number of constraints kept.</summary>
  public int Count { get; private set; }

  /// <summary>The number of constraints dropped because their variable had <see cref="MaxPerValue"/> already.</summary>
  public int Dropped { get; private set; }

  /// <summary>Adds <c>x − y ≤ c</c>: tightens an existing constraint between the two, else keeps it unless <c>x</c> has its limit.</summary>
  /// <param name="x">The left variable.</param>
  /// <param name="y">The right variable.</param>
  /// <param name="c">The bound.</param>
  /// <param name="view">How both are read.</param>
  public void Add(IrExpr x, IrExpr y, BigInteger c, Signedness view) {
    if (x == y)
      return;

    if (!this._edges.TryGetValue((x, view), out var edges))
      this._edges[(x, view)] = edges = [];

    for (var index = 0; index < edges.Count; ++index)
      if (edges[index].Y == y) {
        if (c < edges[index].C)
          edges[index] = (y, c);

        return;
      }

    if (edges.Count >= MaxPerValue) {
      ++this.Dropped;
      return;
    }

    edges.Add((y, c));
    ++this.Count;
  }

  /// <summary>The smallest derivable bound on <c>x − y</c>.</summary>
  /// <param name="x">The left variable.</param>
  /// <param name="y">The right variable.</param>
  /// <param name="view">How both are read.</param>
  /// <returns>The bound, 0 for <c>x − x</c>; <see langword="null"/> when nothing is derivable.</returns>
  public BigInteger? Bound(IrExpr x, IrExpr y, Signedness view) {
    if (x == y)
      return BigInteger.Zero;

    BigInteger? best = null;
    void Walk(IrExpr from, BigInteger sum, int edges) {
      if (!this._edges.TryGetValue((from, view), out var next))
        return;

      foreach (var (to, c) in next) {
        if (to == y) {
          if (best is null || sum + c < best)
            best = sum + c;
        } else if (edges < MaxIntermediates && to != x) {
          Walk(to, sum + c, edges + 1);
        }
      }
    }

    Walk(x, BigInteger.Zero, 0);
    return best;
  }

  /// <summary>Every variable the closure bounds <c>x</c> against, with its bound.</summary>
  /// <param name="x">The left variable.</param>
  /// <param name="view">How the variables are read.</param>
  /// <returns>The bounds, one per variable, in the order first found.</returns>
  public IReadOnlyList<(IrExpr Y, BigInteger C)> From(IrExpr x, Signedness view) {
    var found = new List<IrExpr>();
    void Walk(IrExpr from, int edges) {
      if (!this._edges.TryGetValue((from, view), out var next))
        return;

      foreach (var (to, _) in next) {
        if (to != x && !found.Contains(to))
          found.Add(to);

        if (edges < MaxIntermediates && to != x)
          Walk(to, edges + 1);
      }
    }

    Walk(x, 0);
    return [.. found.ConvertAll(y => (y, this.Bound(x, y, view)!.Value))];
  }

  /// <summary>Whether the constraints contradict each other: a variable derivably less than itself.</summary>
  public bool IsContradictory {
    get {
      foreach (var ((x, view), _) in this._edges) {
        BigInteger? cycle = null;
        foreach (var (y, c) in this._edges[(x, view)])
          if (this.Bound(y, x, view) is { } back && (cycle is null || c + back < cycle))
            cycle = c + back;

        if (cycle < 0)
          return true;
      }

      return false;
    }
  }

}
