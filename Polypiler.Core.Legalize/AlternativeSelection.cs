using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Legalize;

/// <summary>
/// The alternatives of a module at the backend (ADR 0400): every backend's legalization selects one part of
/// each before anything else, and every backend's check refuses a module that still holds one
/// (<c>PLY0102</c>), so that no backend writes an alternative. Until the selection by capability and cost
/// (#2195) exists, the chosen part is selected: the code the rules recovered, as before alternatives existed.
/// </summary>
public static class AlternativeSelection {

  /// <summary>The construct <c>PLY0102</c> names for an alternative left in a module.</summary>
  public const string Construct = "an alternative that legalization did not select";

  /// <summary>The module with one part of every alternative selected; the module itself when it holds none.</summary>
  /// <param name="module">The module, as the optimizer left it.</param>
  /// <returns>The module without alternatives.</returns>
  public static IrModule Select(IrModule module) => IrAlternatives.Chosen(module);

  /// <summary>The refusal of every function that still holds an alternative, <c>PLY0102</c>.</summary>
  /// <param name="module">The module a backend is about to write.</param>
  /// <param name="target">The name of the target language.</param>
  /// <returns>One refusal per function holding an alternative; empty when none does.</returns>
  public static IReadOnlyList<Diagnostic> Refusals(IrModule module, string target) {
    ArgumentNullException.ThrowIfNull(module);
    return [.. IrAlternatives.Holding(module).Select(function => Diagnostic.Create(IrBlockValues.Unwritten, null, function.Name, target, Construct))];
  }

}
