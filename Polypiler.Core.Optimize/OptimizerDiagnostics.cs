namespace Polypiler.Core.Optimize;

/// <summary>The diagnostics of the optimizer, as <c>spec/diagnostics.yaml</c> registers them.</summary>
public static class OptimizerDiagnostics {

  /// <summary>
  /// <c>PLY0401</c>: the check of a rule failed with an exception; the rule is refused there and the
  /// pipeline goes on (#1998). Arguments: the rule, the site, the exception type and message.
  /// </summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor RuleFailed = new("PLY0401", DiagnosticSeverity.Warning, null,
    "internal error in rule {0} at {1}: {2}; the rewrite was not applied", "recognition.rule-failure");

}
