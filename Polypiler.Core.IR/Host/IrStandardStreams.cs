using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// The encoding of the standard streams of a module (ADR 0010, amendment of #3977): UTF-8 unless the module
/// says otherwise (<see cref="IrModule.StandardStreams"/>), and the refusal of a backend that cannot write the
/// encoding the module asks for, where the module writes standard output or standard error or reads standard input.
/// </summary>
public static class IrStandardStreams {

  /// <summary>The code of standard streams whose encoding the target does not write.</summary>
  public const string Unwritten = "PLY0104";

  /// <summary>The registered diagnostic of <see cref="Unwritten"/>, as <c>spec/diagnostics.yaml</c> records it.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor UnwrittenDescriptor = new(Unwritten, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "ir.standard-streams");

  /// <summary>Whether a module writes standard output or standard error or reads standard input.</summary>
  /// <param name="module">The module.</param>
  /// <returns>Whether a function of the module holds such an operation.</returns>
  public static bool Uses(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return module.Functions.Any(function => IrTree.Nodes(function.Body).Any(node => node is IrHost { Op: IrHostOp.WriteOutput or IrHostOp.WriteError or IrHostOp.Input }));
  }

  /// <summary>
  /// The refusal of a module whose standard streams are of an encoding the backend does not write, where the
  /// module uses them: one diagnostic naming the encoding and the backend.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <param name="backend">The name of the backend, as <c>--to</c> names it.</param>
  /// <param name="written">The encodings of the standard streams the backend writes.</param>
  /// <returns>The diagnostic; empty where the backend writes the encoding or the module uses no standard stream.</returns>
  public static IReadOnlyList<Diagnostic> Refusals(IrModule module, string backend, IReadOnlyCollection<IrTextEncoding> written) {
    ArgumentNullException.ThrowIfNull(written);
    if (!Uses(module) || written.Contains(module.StandardStreams))
      return [];

    return [UnwrittenDescriptor.At($"standard streams of {Name(module.StandardStreams)} cannot be written by the {backend} backend")];
  }

  /// <summary>How the refusal names an encoding.</summary>
  private static string Name(IrTextEncoding encoding) => encoding == IrTextEncoding.Latin1 ? "a byte per character (latin1)" : encoding.ToString().ToLowerInvariant();

}
