using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// The effects of references (ADR 0013 decision 3): a function reads and writes the place a parameter
/// passed by reference names as <see cref="IrPlaceKind.Referent"/>, and a call puts the places of its
/// arguments in its stead.
/// </summary>
internal static class IrReferenceEffects {

  /// <summary>Whether a summary names the place of a parameter passed by reference.</summary>
  public static bool Names(IrEffects effects)
    => effects.Reads.Concat(effects.Writes).Any(place => place.Kind == IrPlaceKind.Referent);

  /// <summary>
  /// The summary of a function as one call sees it: the place of each parameter passed by reference
  /// replaced by the places its argument binds, and dropped for an argument that is a value, which the
  /// call copied into a variable of its own.
  /// </summary>
  /// <param name="effects">The summary of the function.</param>
  /// <param name="parameters">Its parameters; <see langword="null"/> for a function the module has none of, whose summary is the worst case.</param>
  /// <param name="arguments">For each argument, the places it binds, or <see langword="null"/> for a value.</param>
  public static IrEffects Instantiate(IrEffects effects, IReadOnlyList<IrLocal>? parameters, IReadOnlyList<IReadOnlySet<IrPlace>?> arguments) {
    if (parameters is null || !Names(effects))
      return effects;

    IReadOnlySet<IrPlace> Put(IReadOnlySet<IrPlace> places) {
      if (!places.Any(place => place.Kind == IrPlaceKind.Referent))
        return places;

      var result = new HashSet<IrPlace>();
      foreach (var place in places) {
        if (place.Kind != IrPlaceKind.Referent) {
          result.Add(place);
          continue;
        }

        // A value, which the call copied, binds no place of the caller.
        var index = parameters.ToList().FindIndex(parameter => parameter.IsReference && parameter.Name == place.Name);
        if (arguments.ElementAtOrDefault(index) is { } bound)
          result.UnionWith(bound);
      }

      return result;
    }

    return effects with { Reads = Put(effects.Reads), Writes = Put(effects.Writes), Volatile = Put(effects.Volatile) };
  }

}
