using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace Polypiler.Core.Analysis.Manager;

/// <summary>
/// What a pass declares still valid after it changed the IR. It is conservative by default: a pass that
/// changed something preserves nothing unless it names what it kept. A preserved analysis whose
/// dependency was dropped is dropped too, whatever the set says.
/// </summary>
public sealed class PreservedAnalyses {

  private readonly ImmutableHashSet<AnalysisKey> _keys;

  private PreservedAnalyses(bool all, bool cfg, ImmutableHashSet<AnalysisKey> keys) {
    this.PreservesAll = all;
    this.PreservesCfg = cfg;
    this._keys = keys;
  }

  /// <summary>Every analysis stays valid: the pass changed nothing.</summary>
  public static PreservedAnalyses All { get; } = new(true, true, ImmutableHashSet.Create<AnalysisKey>(ReferenceEqualityComparer.Instance));

  /// <summary>No analysis is known to stay valid.</summary>
  public static PreservedAnalyses None { get; } = new(false, false, ImmutableHashSet.Create<AnalysisKey>(ReferenceEqualityComparer.Instance));

  /// <summary>Whether the set keeps every analysis.</summary>
  public bool PreservesAll { get; }

  /// <summary>Whether the set keeps every analysis of the shape of the function (<see cref="AnalysisKey.Cfg"/>).</summary>
  public bool PreservesCfg { get; }

  /// <summary>The set that keeps an analysis besides what this one keeps.</summary>
  /// <param name="key">The analysis.</param>
  /// <returns>The new set.</returns>
  public PreservedAnalyses Preserve(AnalysisKey key) {
    ArgumentNullException.ThrowIfNull(key);
    return this.PreservesAll ? this : new(false, this.PreservesCfg, this._keys.Add(key));
  }

  /// <summary>The set that keeps every analysis of the shape of the function besides what this one keeps.</summary>
  /// <returns>The new set.</returns>
  public PreservedAnalyses PreserveCfg() => this.PreservesCfg ? this : new(false, true, this._keys);

  /// <summary>Whether the set names an analysis as still valid, before its dependencies are considered.</summary>
  /// <param name="key">The analysis.</param>
  /// <returns><see langword="true"/> when it is kept.</returns>
  public bool IsPreserved(AnalysisKey key) {
    ArgumentNullException.ThrowIfNull(key);
    return this.PreservesAll || this.PreservesCfg && key.Cfg || this._keys.Contains(key);
  }

}
