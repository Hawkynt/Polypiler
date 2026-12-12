using System;
using System.Globalization;

namespace Polypiler.Core.DataFlow;

/// <summary>
/// The diagnostics of the data-flow IR (DIR), as <c>spec/diagnostics.yaml</c> registers them in the
/// dataflow block <c>PLY4100</c>–<c>PLY4199</c>.
/// </summary>
public static class DataFlowDiagnostics {

  /// <summary><c>PLY4106</c>: DIR text that does not parse. Arguments: the line, the reason.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Syntax = new("PLY4106", DiagnosticSeverity.Error, ExitCode.InvalidSource, "DIR text line {0}: {1}", "dataflow.dir.syntax");

  /// <summary>The diagnostic of text that does not parse.</summary>
  /// <param name="line">The 1-based line.</param>
  /// <param name="reason">What is wrong.</param>
  /// <returns>The diagnostic, at the line.</returns>
  public static Diagnostic SyntaxAt(int line, string reason)
    => Syntax.At(string.Format(CultureInfo.InvariantCulture, Syntax.MessageFormat, line, reason), line: line);

}

/// <summary>A diagnostic of the data-flow IR as an exception.</summary>
/// <param name="diagnostic">The diagnostic.</param>
public sealed class DirException(Diagnostic diagnostic) : Exception(diagnostic?.ToString()) {

  /// <summary>The diagnostic.</summary>
  public Diagnostic Diagnostic { get; } = diagnostic ?? throw new ArgumentNullException(nameof(diagnostic));

}
