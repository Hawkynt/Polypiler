using System;
using System.Globalization;
using Polypiler.Core.IR;

namespace Polypiler.Core.DataFlow;

/// <summary>
/// The diagnostics of the data-flow IR (DIR), as <c>spec/diagnostics.yaml</c> registers them in the
/// dataflow block <c>PLY4100</c>–<c>PLY4199</c>.
/// </summary>
public static class DataFlowDiagnostics {

  /// <summary><c>PLY4100</c>: an operand, a result or a terminator operand of the wrong type. Arguments: the function, the block, the place (<c>instruction 2</c> or <c>terminator</c>), what is wrong.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor IllTyped = new("PLY4100", DiagnosticSeverity.Error, ExitCode.InternalError, "DIR '{0}' block {1} {2}: {3}", "dataflow.dir.verifier");

  /// <summary><c>PLY4101</c>: a use its definition does not dominate. Arguments: the function, the value, the block of the use.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NotDominated = new("PLY4101", DiagnosticSeverity.Error, ExitCode.InternalError, "DIR '{0}': use of {1} in block {2} is not dominated by its definition", "dataflow.dir.verifier");

  /// <summary><c>PLY4102</c>: an edge whose arguments do not fit the parameters of its target. Arguments: the function, the edge, the block, the target, what is wrong.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor EdgeArguments = new("PLY4102", DiagnosticSeverity.Error, ExitCode.InternalError, "DIR '{0}': edge {1} of block {2} to block {3} {4}", "dataflow.dir.verifier");

  /// <summary><c>PLY4104</c>: a block of the wrong structure. Arguments: the function, the block, the reason.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Malformed = new("PLY4104", DiagnosticSeverity.Error, ExitCode.InternalError, "DIR '{0}' block {1}: {2}", "dataflow.dir.verifier");

  /// <summary><c>PLY4108</c>: a call whose arguments do not fit the signature of the function called. Arguments: the function, the callee, what is wrong.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor CallArguments = new("PLY4108", DiagnosticSeverity.Error, ExitCode.InternalError, "DIR '{0}': call of '{1}'{2}", "dataflow.dir.verifier");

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

  /// <summary>The diagnostic of a value of the wrong type.</summary>
  /// <param name="function">The name of the function.</param>
  /// <param name="block">The name of the block.</param>
  /// <param name="place"><c>instruction</c> and its index in the block, or <c>terminator</c>.</param>
  /// <param name="problem">What is wrong, for example <c>operand 0 of 'add.i32' has type i64, expected i32</c>.</param>
  /// <param name="origin">Where the instruction came from; <see langword="null"/> for nowhere known.</param>
  /// <returns>The diagnostic, at the origin's source location when it has one.</returns>
  public static Diagnostic IllTypedAt(string function, string block, string place, string problem, SourceSpan? origin = null)
    => At(IllTyped, origin, function, block, place, problem);

  /// <summary>The diagnostic of a use its definition does not dominate.</summary>
  /// <param name="function">The name of the function.</param>
  /// <param name="value">The name of the value used.</param>
  /// <param name="block">The name of the block of the use.</param>
  /// <param name="origin">Where the instruction that uses it came from; <see langword="null"/> for a terminator or nowhere known.</param>
  /// <returns>The diagnostic.</returns>
  public static Diagnostic NotDominatedAt(string function, string value, string block, SourceSpan? origin = null)
    => At(NotDominated, origin, function, value, block);

  /// <summary>The diagnostic of an edge whose arguments do not fit its target.</summary>
  /// <param name="function">The name of the function.</param>
  /// <param name="edge">The index of the edge in the terminator.</param>
  /// <param name="block">The name of the block whose terminator holds the edge.</param>
  /// <param name="target">The name of the target.</param>
  /// <param name="problem">What is wrong: <c>passes 2 arguments, the target has 1 parameter</c> or <c>argument 0 has type i64, parameter has i32</c>.</param>
  /// <returns>The diagnostic.</returns>
  public static Diagnostic EdgeArgumentsAt(string function, int edge, string block, string target, string problem)
    => At(EdgeArguments, null, function, edge, block, target, problem);

  /// <summary>The diagnostic of a block of the wrong structure.</summary>
  /// <param name="function">The name of the function.</param>
  /// <param name="block">The name of the block.</param>
  /// <param name="reason">The reason, for example <c>no terminator</c>.</param>
  /// <returns>The diagnostic.</returns>
  public static Diagnostic MalformedAt(string function, string block, string reason)
    => At(Malformed, null, function, block, reason);

  /// <summary>The diagnostic of a call whose arguments do not fit the signature of its callee.</summary>
  /// <param name="function">The name of the function that calls.</param>
  /// <param name="callee">The name of the function called.</param>
  /// <param name="problem">What is wrong, with its separator: <c> with 1 arguments, it takes 2</c> or <c>: argument 0 has type i64, expected i32</c>.</param>
  /// <param name="origin">Where the call came from; <see langword="null"/> for nowhere known.</param>
  /// <returns>The diagnostic.</returns>
  public static Diagnostic CallArgumentsAt(string function, string callee, string problem, SourceSpan? origin = null)
    => At(CallArguments, origin, function, callee, problem);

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

  private static Diagnostic At(DiagnosticDescriptor descriptor, SourceSpan? origin, params object[] arguments)
    => descriptor.At(string.Format(CultureInfo.InvariantCulture, descriptor.MessageFormat, arguments), line: origin?.StartLine ?? 0, column: origin?.StartColumn ?? 0);

}

/// <summary>A diagnostic of the data-flow IR as an exception.</summary>
/// <param name="diagnostic">The diagnostic.</param>
public sealed class DirException(Diagnostic diagnostic) : Exception(diagnostic?.ToString()) {

  /// <summary>The diagnostic.</summary>
  public Diagnostic Diagnostic { get; } = diagnostic ?? throw new ArgumentNullException(nameof(diagnostic));

}
