using System.Collections.Generic;

namespace Polypiler.Core.IR;

/// <summary>How much a fact is worth (#1998), shared by recognition, recovery and the optimizer.</summary>
public enum FactStatus {

  /// <summary>Shown: by the IR itself, by a proof or by a checked certificate. It may drive any rewrite.</summary>
  Proven,

  /// <summary>Taken on trust from an option or a contract, such as a calling convention. It drives a rewrite only where the run authorises its source.</summary>
  Assumed,

  /// <summary>Guessed, such as a name or a likely type. It is for naming and presentation and never drives a rewrite.</summary>
  Hypothesised

}

/// <summary>A fact about the value of a variable: wherever the variable is read, it holds <paramref name="Value"/>.</summary>
/// <param name="Local">The variable.</param>
/// <param name="Value">What it holds.</param>
/// <param name="Status">How much the fact is worth.</param>
/// <param name="Source">Where it comes from: the option, the contract, the proof or the heuristic that stated it.</param>
public sealed record IrValueFact(IrLocal Local, IrExpr Value, FactStatus Status, string Source) {

  /// <summary>Whether the fact may drive a rewrite: a proven fact always, an assumed one when its source is authorised, a hypothesised one never.</summary>
  /// <param name="authorised">The sources of assumptions the run authorises.</param>
  /// <returns><see langword="true"/> when a rewrite may rely on the fact.</returns>
  public bool Enables(IReadOnlySet<string> authorised) => this.Status switch {
    FactStatus.Proven => true,
    FactStatus.Assumed => authorised.Contains(this.Source),
    _ => false
  };

}
