using System;
using System.Globalization;

namespace Polypiler.Core.DataFlow;

/// <summary>
/// The diagnostics of the data-flow IR (DIR), as <c>spec/diagnostics.yaml</c> registers them in the
/// dataflow block <c>PLY4100</c>–<c>PLY4199</c>.
/// </summary>
public static class DataFlowDiagnostics {

  /// <summary><c>PLY4103</c>: a function <see cref="DirToTree"/> structures through a dispatch loop. Arguments: the function, the reason.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Dispatched = new("PLY4103", DiagnosticSeverity.Info, null, "'{0}': structured through a dispatch loop ({1})", "dataflow.dir.structuring");

  /// <summary><c>PLY4105</c>: a run of <see cref="DirInterpreter"/> that needs more steps than its budget. Arguments: the budget, the function.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Budget = new("PLY4105", DiagnosticSeverity.Error, ExitCode.InternalError, "DIR interpreter step budget of {0} exhausted in '{1}'", "dataflow.dir.budget");

  /// <summary><c>PLY4107</c>: a function <see cref="TreeToDir"/> leaves as a tree. Arguments: the function, the construct.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor StaysTree = new("PLY4107", DiagnosticSeverity.Warning, null, "'{0}' stays a tree: {1} has no DIR form yet", "dataflow.dir.construction");

  /// <summary><c>PLY4106</c>: DIR text that does not parse. Arguments: the line, the reason.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Syntax = new("PLY4106", DiagnosticSeverity.Error, ExitCode.InvalidSource, "DIR text line {0}: {1}", "dataflow.dir.syntax");

  /// <summary>The diagnostic of text that does not parse.</summary>
  /// <param name="line">The 1-based line.</param>
  /// <param name="reason">What is wrong.</param>
  /// <returns>The diagnostic, at the line.</returns>
  public static Diagnostic SyntaxAt(int line, string reason)
    => Syntax.At(string.Format(CultureInfo.InvariantCulture, Syntax.MessageFormat, line, reason), line: line);

  /// <summary>The diagnostic of a function the conversion leaves as a tree.</summary>
  /// <param name="function">The name of the function.</param>
  /// <param name="construct">What has no DIR form, for example <c>await</c>.</param>
  /// <returns>The diagnostic.</returns>
  public static Diagnostic StaysTreeFor(string function, string construct)
    => StaysTree.At(string.Format(CultureInfo.InvariantCulture, StaysTree.MessageFormat, function, construct));

  /// <summary>The diagnostic of a function structured through a dispatch loop.</summary>
  /// <param name="function">The name of the function.</param>
  /// <param name="reason">Why: an irreducible loop, or the size over the budget.</param>
  /// <returns>The diagnostic.</returns>
  public static Diagnostic DispatchedFor(string function, string reason)
    => Dispatched.At(string.Format(CultureInfo.InvariantCulture, Dispatched.MessageFormat, function, reason));

  /// <summary>The diagnostic of a run that exhausted its budget.</summary>
  /// <param name="budget">The most steps the run could take.</param>
  /// <param name="function">The function running when the budget ran out.</param>
  /// <returns>The diagnostic.</returns>
  public static Diagnostic BudgetExhausted(long budget, string function)
    => Budget.At(string.Format(CultureInfo.InvariantCulture, Budget.MessageFormat, budget, function));

}

/// <summary>A diagnostic of the data-flow IR as an exception.</summary>
/// <param name="diagnostic">The diagnostic.</param>
public sealed class DirException(Diagnostic diagnostic) : Exception(diagnostic?.ToString()) {

  /// <summary>The diagnostic.</summary>
  public Diagnostic Diagnostic { get; } = diagnostic ?? throw new ArgumentNullException(nameof(diagnostic));

}
