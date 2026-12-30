using System.Text;

namespace Polypiler.Core.IR;

/// <summary>Why a rewrite was refused (#1998): one code per kind of check, shared by recognition, recovery and the optimizer.</summary>
public enum RefusalReason {

  /// <summary>The candidate is not the form the rule rewrites: another operation, a gap, a second variable, a width the rule does not take.</summary>
  Shape,

  /// <summary>Something the rewrite would move, merge or drop has an effect.</summary>
  Effects,

  /// <summary>Two accesses may reach the same storage.</summary>
  Alias,

  /// <summary>A value may lie outside the range the rewrite needs.</summary>
  Bounds,

  /// <summary>An access is volatile and must happen as written.</summary>
  Volatility,

  /// <summary>The rewrite would change the kind or the order of a trap.</summary>
  TrapOrder,

  /// <summary>The target has no operation the rewrite needs.</summary>
  TargetCapability,

  /// <summary>The rewrite would not pay: the result is no better, or the candidate is too large to try.</summary>
  Profitability,

  /// <summary>The equivalence of the rewrite was refuted or could not be shown.</summary>
  Proof,

  /// <summary>The compatibility contract keeps what the rewrite would change (ADR 0014).</summary>
  Contract,

  /// <summary>The check of the rule failed with an exception: an internal error, reported as a diagnostic as well.</summary>
  Error

}

/// <summary>Where a rewrite was considered: the function and the path of its statement, 1-based from the body inwards.</summary>
/// <param name="Function">The function.</param>
/// <param name="Position">The path of the statement, such as <c>2.1</c>; empty where no statement is known.</param>
public sealed record RemarkSite(string Function, string Position) {

  /// <inheritdoc/>
  public override string ToString() => this.Position.Length == 0 ? $"'{this.Function}'" : $"'{this.Function}' statement {this.Position}";

}

/// <summary>What a pass reports of a rewrite it considered (#1998): that it applied it, or why it did not.</summary>
/// <param name="Rule">The optimization number.</param>
/// <param name="Site">Where.</param>
public abstract record RewriteRemark(string Rule, RemarkSite Site) {

  /// <summary>The name of a reason code, as remarks print it: the code in lower case, words joined by hyphens.</summary>
  /// <param name="reason">The code.</param>
  /// <returns>The name, such as <c>trap-order</c>.</returns>
  public static string NameOf(RefusalReason reason) {
    var name = reason.ToString();
    var text = new StringBuilder();
    foreach (var letter in name) {
      if (char.IsUpper(letter) && text.Length > 0)
        text.Append('-');

      text.Append(char.ToLowerInvariant(letter));
    }

    return text.ToString();
  }

}

/// <summary>A rewrite that applied, with the proof that justifies it.</summary>
/// <param name="Rule">The optimization number.</param>
/// <param name="Site">Where.</param>
/// <param name="Proof">The proof class or the prover's verdict; <see langword="null"/> for a rule whose match is its own justification.</param>
/// <param name="Detail">What the proof showed: the recovered operation and its source form; <see langword="null"/> without a proof.</param>
public sealed record AppliedRemark(string Rule, RemarkSite Site, string? Proof, string? Detail = null) : RewriteRemark(Rule, Site) {

  /// <inheritdoc/>
  public override string ToString() => $"{this.Rule} applied: {this.Site}" + (this.Detail is null ? "" : $": {this.Detail}") + (this.Proof is null ? "" : $" [proof: {this.Proof}]");

}

/// <summary>A rewrite that was refused, with the check that refused it.</summary>
/// <param name="Rule">The optimization number.</param>
/// <param name="Site">Where.</param>
/// <param name="Reason">The code of the check.</param>
/// <param name="Detail">What the check found.</param>
public sealed record RefusedRemark(string Rule, RemarkSite Site, RefusalReason Reason, string Detail) : RewriteRemark(Rule, Site) {

  /// <inheritdoc/>
  public override string ToString() => $"{this.Rule} refused ({NameOf(this.Reason)}): {this.Site}: {this.Detail}";

}
