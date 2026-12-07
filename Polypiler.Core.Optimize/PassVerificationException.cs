using System;
using System.Collections.Generic;

namespace Polypiler.Core.Optimize;

/// <summary>
/// A rule or pass left a function the verifier rejects (#157): an internal error of the compiler, so
/// <c>translate</c> reports <c>PLY0353</c> and writes nothing. Only the functions the rewrite changed
/// are verified again, the rest being as the verifier last accepted them.
/// </summary>
public sealed class PassVerificationException : InvalidOperationException {

  /// <summary><c>PLY0353</c>: a pass produced invalid IR. Arguments: the pass, the function, what the verifier says.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Descriptor = new("PLY0353", DiagnosticSeverity.Error, ExitCode.InternalError,
    "pass '{0}' produced invalid IR in '{1}': {2}", "optimize.pass-verification");

  /// <summary>Makes the exception.</summary>
  /// <param name="pass">The optimization number of the rule or pass.</param>
  /// <param name="function">The function it left invalid.</param>
  /// <param name="problems">What the verifier says, one entry per violated rule.</param>
  public PassVerificationException(string pass, string function, IReadOnlyList<string> problems)
    : base($"pass '{pass}' produced invalid IR in '{function}': {string.Join("; ", problems)}") {
    this.Pass = pass;
    this.Function = function;
    this.Problems = problems;
  }

  /// <summary>The optimization number of the rule or pass.</summary>
  public string Pass { get; }

  /// <summary>The function it left invalid.</summary>
  public string Function { get; }

  /// <summary>What the verifier says.</summary>
  public IReadOnlyList<string> Problems { get; }

  /// <summary>The exception as the diagnostic <c>translate</c> reports.</summary>
  public Diagnostic Diagnostic => Diagnostic.Create(Descriptor, null, this.Pass, this.Function, string.Join("; ", this.Problems));

}
