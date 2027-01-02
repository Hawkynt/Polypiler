using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// The array globals a module replaces (#3938): those an <see cref="IrGlobalAssign"/> of some function, a lambda in it or the module's
/// initializer gives another array. A backend writes them in the form it gives a reassignable array local or field; every other array
/// global holds one array for the whole life of the module and keeps its fixed form.
/// </summary>
public static class IrReplacedGlobals {

  /// <summary>The code of an array global a statement replaces, which the target does not write yet (#3938).</summary>
  public const string Unwritten = "PLY0174";

  /// <summary>The registered diagnostic of <see cref="Unwritten"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnwrittenDescriptor = new(Unwritten, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "ir.replaced-array-global");

  /// <summary>The refusals of a module for a backend that does not write a replaced array global: one per such global, naming it and the backend.</summary>
  /// <param name="module">The module.</param>
  /// <param name="backend">The name of the backend, as <c>--to</c> names it.</param>
  /// <returns>The diagnostics, in the order of the globals; empty where the module replaces none.</returns>
  public static IReadOnlyList<Diagnostic> Refusals(IrModule module, string backend) {
    var replaced = Of(module);
    return [.. module.Globals.Where(global => replaced.Contains(global.Name))
      .Select(global => UnwrittenDescriptor.At($"the replaced array global {global.Name} cannot be written by the {backend} backend yet"))];
  }

  /// <summary>The array globals of a module that a statement assigns, by name.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The names; empty where no array global is replaced.</returns>
  public static IReadOnlySet<string> Of(IrModule module) => Assignments(module).Select(assign => assign.Global.Name).ToHashSet(System.StringComparer.Ordinal);

  /// <summary>The statements of a module that give an array global another array.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The assignments; empty where no array global is replaced.</returns>
  public static IEnumerable<IrGlobalAssign> Assignments(IrModule module) => AllAssignments(module).Where(assign => assign.Global.Type.IsArray);

  /// <summary>The statements of a module that give a global of any type another value.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The assignments; empty where no global is given one.</returns>
  public static IEnumerable<IrGlobalAssign> AllAssignments(IrModule module)
    => module.Functions.SelectMany(function => IrClosures.Within(function.Body)
        // An assignment that is a value stands in the block of a block value.
        .Concat(IrTree.Nodes(function.Body).OfType<IrBlockValue>().SelectMany(value => IrClosures.Within(value.Body)))).OfType<IrGlobalAssign>();

}
