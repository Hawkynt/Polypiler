using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>How much a fact is worth (#1998, ADR 0200), shared by recognition, recovery and the optimizer.</summary>
public enum FactStatus {

  /// <summary>Shown: by the IR itself, by a proof or by a checked certificate. It may drive any rewrite.</summary>
  Proven,

  /// <summary>Proven inside the region a runtime check of the fact dominates (<see cref="IrValueFact.Scope"/>). It drives a rewrite there and nowhere else.</summary>
  Guarded,

  /// <summary>Taken on trust from an option or a contract, such as a calling convention. It drives a rewrite only where the run authorises its source.</summary>
  Assumed,

  /// <summary>Seen in a profile or a trace. It drives no rewrite; it may only justify building a guarded version, inside which the same fact is <see cref="Guarded"/>.</summary>
  Observed,

  /// <summary>Guessed, such as a name or a likely type. It is for naming and presentation and never drives a rewrite.</summary>
  Hypothesised

}

/// <summary>A check that holds at a point of the tree: the condition of an enclosing <c>if</c> and the arm the point lies in.</summary>
/// <param name="Condition">The condition the <c>if</c> tests.</param>
/// <param name="Holds"><see langword="true"/> in the then-arm, where the condition holds; <see langword="false"/> in the else-arm.</param>
public sealed record IrGuard(IrExpr Condition, bool Holds);

/// <summary>
/// The region of a function in which a fact holds (ADR 0200 §2): the whole function, or the arm of an <c>if</c>
/// whose check the fact rests on. A guarded fact names the site of its check.
/// </summary>
/// <param name="Guard">The check whose arm the region is; <see langword="null"/> for the whole function.</param>
/// <param name="Site">Where the check is, for remarks (<c>guarded:&lt;site&gt;</c>); <see langword="null"/> for a fact that rests on no check.</param>
public sealed record IrFactScope(IrGuard? Guard, string? Site) {

  /// <summary>The whole function, resting on no check: the scope of every fact but a guarded one.</summary>
  public static IrFactScope Function { get; } = new(null, null);

  /// <summary>The arm of an <c>if</c> testing <paramref name="condition"/>: the then-arm, or the else-arm when <paramref name="holds"/> is <see langword="false"/>.</summary>
  /// <param name="condition">The condition of the check.</param>
  /// <param name="site">Where the check is.</param>
  /// <param name="holds">Which arm.</param>
  /// <returns>The scope.</returns>
  public static IrFactScope Arm(IrExpr condition, string site, bool holds = true) {
    ArgumentNullException.ThrowIfNull(condition);
    ArgumentException.ThrowIfNullOrEmpty(site);
    return new(new IrGuard(condition, holds), site);
  }

  /// <summary>The whole function after a check at its entry, which every path passes before the body runs.</summary>
  /// <param name="site">Where the check is.</param>
  /// <returns>The scope.</returns>
  public static IrFactScope Entry(string site) {
    ArgumentException.ThrowIfNullOrEmpty(site);
    return new(null, site);
  }

  /// <summary>Whether a point lies in the scope: always for the whole function; for an arm, when one of the guards holding at the point is that arm.</summary>
  /// <param name="guards">The guards that hold at the point, the outermost first.</param>
  /// <param name="sameCondition">When two conditions are the same tree.</param>
  /// <returns><see langword="true"/> when the point lies in the scope.</returns>
  public bool Contains(IReadOnlyList<IrGuard> guards, IEqualityComparer<IrExpr> sameCondition) {
    ArgumentNullException.ThrowIfNull(guards);
    ArgumentNullException.ThrowIfNull(sameCondition);
    return this.Guard is not { } guard || guards.Any(held => held.Holds == guard.Holds && sameCondition.Equals(held.Condition, guard.Condition));
  }

}

/// <summary>A fact about the value of a variable: wherever the variable is read inside <see cref="Scope"/>, it holds <paramref name="Value"/>.</summary>
/// <param name="Local">The variable.</param>
/// <param name="Value">What it holds.</param>
/// <param name="Status">How much the fact is worth.</param>
/// <param name="Source">Where it comes from: the option, the contract, the proof, the profile or the heuristic that stated it.</param>
public sealed record IrValueFact(IrLocal Local, IrExpr Value, FactStatus Status, string Source) {

  /// <summary>
  /// Where the fact holds (ADR 0200 §2); the whole function unless said. A guarded fact names the site of its
  /// check here; one without a site drives nothing, since its scope would be implicit.
  /// </summary>
  public IrFactScope Scope { get; init; } = IrFactScope.Function;

  /// <summary>Whether the fact may drive a rewrite anywhere in the function; <see cref="Enables(IReadOnlySet{string}, IReadOnlyList{IrGuard}, IEqualityComparer{IrExpr})"/> at a point outside every guard.</summary>
  /// <param name="authorised">The sources of assumptions the run authorises.</param>
  /// <returns><see langword="true"/> when a rewrite may rely on the fact.</returns>
  public bool Enables(IReadOnlySet<string> authorised) => this.Enables(authorised, [], EqualityComparer<IrExpr>.Default);

  /// <summary>
  /// Whether the fact may drive a rewrite at a point: a proven fact always; a guarded one when the point lies in
  /// its scope and the scope names its check; an assumed one when its source is authorised; an observed or a
  /// hypothesised one never.
  /// </summary>
  /// <param name="authorised">The sources of assumptions the run authorises.</param>
  /// <param name="guards">The guards that hold at the point (<see cref="IrFactScope.Contains"/>).</param>
  /// <param name="sameCondition">When two conditions are the same tree.</param>
  /// <returns><see langword="true"/> when a rewrite at the point may rely on the fact.</returns>
  public bool Enables(IReadOnlySet<string> authorised, IReadOnlyList<IrGuard> guards, IEqualityComparer<IrExpr> sameCondition) {
    ArgumentNullException.ThrowIfNull(authorised);
    return this.Status switch {
      FactStatus.Proven => true,
      FactStatus.Guarded => this.Scope.Site is not null && this.Scope.Contains(guards, sameCondition),
      FactStatus.Assumed => authorised.Contains(this.Source),
      _ => false
    };
  }

  /// <summary>How a remark names the fact: the variable, the value when it is a constant, and the status - for a guarded fact, the site of its check.</summary>
  public string Describe() {
    var value = this.Value is IrConst constant ? $"{this.Local.Name}={constant.Value}" : this.Local.Name;
    return this.Status == FactStatus.Guarded ? $"{value} guarded:{this.Scope.Site}" : $"{value} {this.Status.ToString().ToLowerInvariant()}";
  }

}
