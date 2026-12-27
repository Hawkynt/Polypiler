using System.Collections.Immutable;

namespace Polypiler.Core.DataFlow.Verification;

/// <summary>What <see cref="DirVerifier"/> found.</summary>
/// <param name="Diagnostics">Every violation, in the order of the functions, their blocks and their instructions.</param>
public sealed record DirVerification(ImmutableArray<Diagnostic> Diagnostics) {

  /// <summary>Whether nothing was violated.</summary>
  public bool IsValid => this.Diagnostics.IsEmpty;

}
