namespace Polypiler.Core.IR.Interpreter;

/// <summary>
/// The diagnostics of <see cref="IrInterpreter.Run"/> (#119). They are returned in an
/// <see cref="Outcome.Aborted"/> result, never thrown.
/// </summary>
public static class InterpreterDiagnostics {

  /// <summary><c>PLY0120</c>: the run reached something it has no meaning for: a variable read before it was given a value, an evaluator that gave no value of its operation's type.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NoMeaning = new("PLY0120", DiagnosticSeverity.Error, ExitCode.InternalError, "{0}", "ir.interp.meaning");

  /// <summary><c>PLY0121</c>: the run took more steps or nested more frames than its budget allows.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Budget = new("PLY0121", DiagnosticSeverity.Error, ExitCode.InternalError, "{0}", "ir.interp.budget");

  /// <summary><c>PLY0122</c>: the arguments do not fit the function, or the function's values do not cross as <see cref="IrValue"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Arguments = new("PLY0122", DiagnosticSeverity.Error, ExitCode.InternalError, "{0}", "ir.interp.arguments");

  /// <summary><c>PLY0123</c>: a call of a foreign function no model covers, or whose model gave a value of another type.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor External = new("PLY0123", DiagnosticSeverity.Error, ExitCode.InternalError, "{0}", "ir.interp.external");

  /// <summary><c>PLY0124</c>: the module does not verify, so nothing of it runs.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unverified = new("PLY0124", DiagnosticSeverity.Error, ExitCode.InternalError, "module does not verify: {0} diagnostics", "ir.interp.verified");

  /// <summary><c>PLY0142</c>: under <see cref="BoundsMode.CheckAll"/>, an access outside its region.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor OutOfRegion = new("PLY0142", DiagnosticSeverity.Error, ExitCode.InternalError, "'{0}' accesses {1}, outside its region", "ir.interp.bounds");

  internal static string Undef(string variable) => $"'Undef' value '%{variable}' was evaluated";

  internal static string WrongResult(string opcode, string got, IrType expected) => $"the evaluator of '{opcode}' gave {got}, not a value of {expected}";

  internal static string Steps(long budget, string function) => $"step budget of {budget} exceeded in '@{function}'";

  internal static string Depth(long depth) => $"call depth {depth} exceeded";

  internal static string Expects(string function, string expected, string got) => $"'@{function}' expects ({expected}), got ({got})";

  internal static string Returns(string function, IrType type) => $"'@{function}' returns {type}, which does not cross as a value";

  internal static string Unmodelled(string function) => $"external '@{function}' has no model";

  internal static string WrongExternalResult(string function, string got, IrType expected) => $"the model of external '@{function}' gave {got}, not a value of {expected}";

}
