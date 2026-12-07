using Polypiler.Core.Recognize;

namespace Polypiler.Core.Verification.Proofs;

/// <summary>
/// Thrown when the proof of a recognition candidate runs out of time before it runs out of work. The
/// work limit gives the same verdict on every machine; the time limit does not, so a rewrite refused for
/// want of time would make the output depend on the machine and its load. The compilation stops instead.
/// </summary>
/// <param name="diagnostic">The diagnostic, <c>PLY0400</c>.</param>
public sealed class ProofTimeLimitException(Diagnostic diagnostic) : RecognitionStopException(diagnostic.Message) {

  /// <summary><c>PLY0400</c>: a recognition proof ran out of time. Arguments: the rule, the time limit in milliseconds.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor TimeLimitExceeded = new("PLY0400", DiagnosticSeverity.Error, ExitCode.BudgetExceeded,
    "the proof of {0} ran out of its time limit of {1} ms before its work limit; the rewrite chosen would depend on the speed of the machine", "recognition.proof-time");

  /// <summary>Why the compilation stopped.</summary>
  public Diagnostic Diagnostic { get; } = diagnostic;

}
