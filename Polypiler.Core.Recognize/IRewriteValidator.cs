using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Recognize;

/// <summary>What a rewrite was shown to be (docs/quality/VERIFICATION.md, the verification chain).</summary>
public enum RewriteEvidence {

  /// <summary>A solver showed that the region gives the same value before and after the rewrite, for every input.</summary>
  Proved,

  /// <summary>Nothing was shown either way: the region is outside the encoding, or the solver gave up; the rewrite rests on its tests.</summary>
  Tested

}

/// <summary>The verdict on one changed region of a function.</summary>
/// <param name="Rule">The rule or pass that made the change.</param>
/// <param name="Function">The function it changed.</param>
/// <param name="Region">Where: the path of 1-based statement positions from the body inwards, and the expression of the statement.</param>
/// <param name="Evidence">What the region was shown to be.</param>
/// <param name="Detail">The proof class, or why nothing was shown.</param>
public sealed record RewriteValidation(string Rule, string Function, string Region, RewriteEvidence Evidence, string Detail) {

  /// <summary>The verdict as a report prints it.</summary>
  public override string ToString() => $"{this.Rule} '{this.Function}' {this.Region}: {(this.Evidence == RewriteEvidence.Proved ? "proved" : "tested")} ({this.Detail})";

}

/// <summary>
/// Checks each actual rewrite of the optimizer (#2240), supplied by the host so that the optimizer does not
/// depend on verification. The optimizer hands it a function before and after a rule application or a pass;
/// a rewrite shown wrong stops the compilation with an exception of the validator.
/// </summary>
public interface IRewriteValidator {

  /// <summary>Checks the changed regions of a function.</summary>
  /// <param name="rule">The rule or pass that changed it.</param>
  /// <param name="before">The function before the change.</param>
  /// <param name="after">The function after it, of the same name.</param>
  /// <param name="assumed">Whether facts that no analysis proved may have driven the change, so that a counterexample may lie outside what the program can reach.</param>
  /// <returns>One verdict per changed region; none when nothing changed.</returns>
  IReadOnlyList<RewriteValidation> Validate(string rule, IrFunction before, IrFunction after, bool assumed);

}
