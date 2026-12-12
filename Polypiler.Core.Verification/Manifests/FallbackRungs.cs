using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Verification.Manifests;

/// <summary>
/// The fallback rung of each function of a translation (#2241), read from what the stages did and
/// never from the name of a backend: <see cref="FallbackRung.Synthesized"/> for a function that reaches,
/// through its calls, an implementation legalization bound from the runtime library
/// (<see cref="IrModule.Implementations"/>); otherwise <see cref="FallbackRung.Recovered"/> for code
/// lifted from machine code and <see cref="FallbackRung.Native"/> for the rest. A function reaching a
/// bound implementation through another one counts as synthesized too, since inlining may have moved
/// that code into it. No stage emulates or interprets yet, so nothing gives the two lower rungs.
/// </summary>
public static class FallbackRungs {

  /// <summary>
  /// The rung of every function of a legalized module that is not itself a bound implementation, read
  /// before the passes over the legalized module inline the implementations away.
  /// </summary>
  /// <param name="legalized">The module as legalization left it.</param>
  /// <param name="recovered">Whether the module was lifted from machine code.</param>
  /// <returns>The rung by function name.</returns>
  public static IReadOnlyDictionary<string, FallbackRung> Of(IrModule legalized, bool recovered) {
    ArgumentNullException.ThrowIfNull(legalized);
    var bound = legalized.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal);
    var callees = legalized.Functions.ToDictionary(function => function.Name, Callees, StringComparer.Ordinal);
    var otherwise = recovered ? FallbackRung.Recovered : FallbackRung.Native;
    return legalized.Functions.Where(function => !bound.Contains(function.Name))
      .ToDictionary(function => function.Name, function => Reaches(function.Name, callees, bound) ? FallbackRung.Synthesized : otherwise, StringComparer.Ordinal);
  }

  /// <summary>
  /// The functions of the written module with their rungs, in the order of the module: the rung read
  /// before the passes, or for a function the passes made, the rung of the function it was copied from,
  /// or, without one, the rung its own calls give it now.
  /// </summary>
  /// <param name="written">The module the backend wrote.</param>
  /// <param name="before">The rungs <see cref="Of"/> read from the legalized module.</param>
  /// <param name="recovered">Whether the module was lifted from machine code.</param>
  /// <returns>One entry per function that is no bound implementation.</returns>
  public static IReadOnlyList<ManifestFunction> Functions(IrModule written, IReadOnlyDictionary<string, FallbackRung> before, bool recovered) {
    ArgumentNullException.ThrowIfNull(written);
    ArgumentNullException.ThrowIfNull(before);
    var now = Of(written, recovered);
    var origins = written.Clones.ToDictionary(clone => clone.Function, clone => clone.Origin, StringComparer.Ordinal);
    FallbackRung RungOf(IrFunction function) {
      if (before.TryGetValue(function.Name, out var rung))
        return rung;

      var origin = function.SpecialisedFrom ?? origins.GetValueOrDefault(function.Name);
      return origin is not null && before.TryGetValue(origin, out var inherited) ? EvidenceNames.Weakest([inherited, now[function.Name]])!.Value : now[function.Name];
    }

    return [.. written.Functions.Where(function => now.ContainsKey(function.Name)).Select(function => new ManifestFunction(function.Name, RungOf(function)))];
  }

  private static HashSet<string> Callees(IrFunction function)
    => [.. IrTree.Nodes(function.Body).Select(node => node switch {
      IrCall call => call.Function,
      IrFunctionRef reference => reference.Function,
      _ => null
    }).OfType<string>()];

  private static bool Reaches(string start, IReadOnlyDictionary<string, HashSet<string>> callees, HashSet<string> bound) {
    var seen = new HashSet<string>(StringComparer.Ordinal) { start };
    var pending = new Stack<string>([start]);
    while (pending.TryPop(out var name))
      foreach (var callee in callees.GetValueOrDefault(name) ?? []) {
        if (bound.Contains(callee))
          return true;
        if (seen.Add(callee))
          pending.Push(callee);
      }

    return false;
  }

}
