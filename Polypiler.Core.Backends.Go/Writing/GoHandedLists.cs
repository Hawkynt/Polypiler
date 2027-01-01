using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// The lists of a module that are private although a call hands them on (#4500): to a parameter the function does not keep,
/// which it uses for nothing but operations on the list and calls that hand it on the same way. Where every call of a private
/// function gives such a list, its parameter is one as well.
/// </summary>
internal sealed class GoHandedLists {

  /// <summary>The parameters nothing keeps, by the function and the position.</summary>
  private readonly HashSet<(string Function, int Index)> _lent = [];

  private readonly Dictionary<string, HashSet<IrStmt>> _appends = new(StringComparer.Ordinal);

  /// <param name="module">The module, as it is written.</param>
  /// <param name="calls">The calls of a function, where the module knows all of them; <see langword="null"/> otherwise.</param>
  public GoHandedLists(IrModule module, Func<string, IReadOnlyList<IrExpr>?> calls) {
    // What an iterator throws comes out after its call; an async function is a call here (GoAsyncFunctions).
    var candidates = module.Functions.Where(function => !function.Body.Statements.Any(IrSequences.Suspends))
      .SelectMany(function => function.Parameters.Select((parameter, index) => (Function: function, Parameter: parameter, Index: index)))
      .Where(place => place.Parameter is { IsReference: false, Type.IsList: true }).ToList();
    this._lent.UnionWith(candidates.Select(place => (place.Function.Name, place.Index)));
    var kept = candidates;
    do {
      kept = [.. candidates.Where(place => this._lent.Contains((place.Function.Name, place.Index)) && place.Function.Body.Statements.Any(statement => GoPrivateLists.Exposes(statement, place.Parameter, this.IsLent)))];
      this._lent.ExceptWith(kept.Select(place => (place.Function.Name, place.Index)));
    } while (kept.Count > 0);

    // From all parameters down to those every call agrees on: a function that calls itself gives the list it got.
    var known = candidates.Select(place => (place.Function, place.Parameter, place.Index, Calls: calls(place.Function.Name))).Where(place => place.Calls is { Count: > 0 }).ToList();
    var handed = new Dictionary<string, IReadOnlyList<(IrExpr Call, int Index)>>(StringComparer.Ordinal);
    var asked = module.Functions.ToList();
    while (asked.Count > 0) {
      foreach (var function in asked)
        (this._appends[function.Name], handed[function.Name]) = GoPrivateLists.Appends(function, known.Where(place => place.Function == function).Select(place => place.Parameter), this.IsLent);

      var given = handed.Values.SelectMany(places => places).ToHashSet(PlaceComparer.Instance);
      var others = known.Where(place => !place.Calls!.All(call => given.Contains((call, place.Index)))).ToList();
      known = [.. known.Except(others)];
      asked = [.. others.Select(place => place.Function).Distinct()];
    }
  }

  /// <summary>The appends of a function to private lists, by reference.</summary>
  /// <param name="function">A function of the module, or one the writer made, which appends to none.</param>
  public HashSet<IrStmt> Appends(IrFunction function) => this._appends.GetValueOrDefault(function.Name, []);

  /// <summary>Whether a call leaves the list it gives a parameter to the caller alone.</summary>
  private bool IsLent(IrExpr call, int index) => GoApartLists.Direct(call) is var (name, _) && this._lent.Contains((name, index));

  /// <summary>Calls are the same by reference: two of the same text are two places.</summary>
  private sealed class PlaceComparer : IEqualityComparer<(IrExpr Call, int Index)> {

    public static PlaceComparer Instance { get; } = new();

    public bool Equals((IrExpr Call, int Index) x, (IrExpr Call, int Index) y) => ReferenceEquals(x.Call, y.Call) && x.Index == y.Index;

    public int GetHashCode((IrExpr Call, int Index) place) => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(place.Call), place.Index);

  }

}
