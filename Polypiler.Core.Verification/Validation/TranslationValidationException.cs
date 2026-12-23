namespace Polypiler.Core.Verification.Validation;

/// <summary>
/// Thrown when <see cref="TranslationValidator"/> shows that a rewrite of the optimizer changed what a pure,
/// loop-free region computes: a defect of the rule, an internal error that stops the compilation (#2240).
/// </summary>
/// <param name="diagnostic">The diagnostic, <c>PLY0309</c>.</param>
public sealed class TranslationValidationException(Diagnostic diagnostic) : System.Exception(diagnostic.Message) {

  /// <summary><c>PLY0309</c>: a rewrite is not equivalent. Arguments: the rule, the function, the counterexample.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor NotEquivalent = new("PLY0309", DiagnosticSeverity.Error, ExitCode.InternalError,
    "rewrite by '{0}' in '{1}' is not equivalent: {2}", "optimization.translation-validation");

  /// <summary>Why the compilation stopped.</summary>
  public Diagnostic Diagnostic { get; } = diagnostic;

}
