using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The elements of arrays and lists whose index something ahead of them shows to be inside (#4522): a condition that compares
/// it with the length, an access, or the length the container was made with. An element counts by the identity of its container
/// and its index, and one that stands in several places by what holds in all of them.
/// </summary>
internal sealed class CppKnownIndices {

  /// <summary>What is known of an index.</summary>
  /// <param name="IsInside">Whether it is from 0 on and below the length.</param>
  /// <param name="IsBelow">Whether it is below the length.</param>
  /// <param name="Least">The least number of elements of its container.</param>
  private readonly record struct Fact(bool IsInside, bool IsBelow, int Least);

  /// <summary>Compares a container and an index by what they are, not by how they are written.</summary>
  private sealed class Identity : IEqualityComparer<(IrExpr Container, IrExpr Index)> {

    public bool Equals((IrExpr Container, IrExpr Index) one, (IrExpr Container, IrExpr Index) other) => ReferenceEquals(one.Container, other.Container) && ReferenceEquals(one.Index, other.Index);

    public int GetHashCode((IrExpr Container, IrExpr Index) element) => RuntimeHelpers.GetHashCode(element.Container) * 31 + RuntimeHelpers.GetHashCode(element.Index);

  }

  private readonly Dictionary<(IrExpr Container, IrExpr Index), Fact> _facts = new(new Identity());

  /// <summary>Adds what is known of an element where it stands.</summary>
  /// <param name="container">The array or the list.</param>
  /// <param name="index">The index.</param>
  /// <param name="isInside">Whether the index is from 0 on and below the length.</param>
  /// <param name="isBelow">Whether it is below the length.</param>
  /// <param name="least">The least number of elements of the container.</param>
  public void Add(IrExpr container, IrExpr index, bool isInside, bool isBelow, int least) {
    var known = this._facts.GetValueOrDefault((container, index), new(true, true, int.MaxValue));
    this._facts[(container, index)] = new(known.IsInside && isInside, known.IsBelow && (isInside || isBelow), int.Min(known.Least, least));
  }

  /// <summary>Whether an index is from 0 on and below the length of its container wherever the element stands.</summary>
  /// <param name="container">The array or the list.</param>
  /// <param name="index">The index.</param>
  /// <param name="ranges">What the ranges of the variables tell.</param>
  public bool IsInside(IrExpr container, IrExpr index, CppProvenRanges ranges) => this._facts.TryGetValue((container, index), out var fact)
    && (fact.IsInside || (fact.IsBelow && ranges.IsInside(index, 1L << 31)) || IsMade(fact, index, ranges));

  /// <summary>Whether the number of elements its container was made with shows an index to be inside, whatever else does.</summary>
  /// <param name="container">The array or the list.</param>
  /// <param name="index">The index.</param>
  /// <param name="ranges">What the ranges of the variables tell.</param>
  public bool IsMade(IrExpr container, IrExpr index, CppProvenRanges ranges) => this._facts.TryGetValue((container, index), out var fact) && IsMade(fact, index, ranges);

  private static bool IsMade(Fact fact, IrExpr index, CppProvenRanges ranges) => CppNamedNumbers.Of(index) is { } number ? number >= 0 && number < fact.Least : ranges.IsInside(index, fact.Least);

}
