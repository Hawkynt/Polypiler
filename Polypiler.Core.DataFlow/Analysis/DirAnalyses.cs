using System;
using Polypiler.Core.Analysis.Manager;

namespace Polypiler.Core.DataFlow.Analysis;

/// <summary>
/// The analyses of a DIR function as keys of the analysis manager (#2211): a pass asks a
/// <see cref="SubjectAnalysisManager{TSubject}"/> of the function for them rather than computing them, and
/// declares what it preserved, as for the tree. The dominator trees and the loops read only the edges of
/// the blocks, so <see cref="PreservedAnalyses.PreserveCfg"/> keeps them; liveness reads the instructions.
/// </summary>
public static class DirAnalyses {

  /// <summary>The dominator tree.</summary>
  public static SubjectAnalysisKey<DirFunction, DominatorTree> Dominators { get; } = new("dir-dominators", static (function, _) => DominatorTree.Compute(function)) { Cfg = true };

  /// <summary>The post-dominator tree.</summary>
  public static SubjectAnalysisKey<DirFunction, PostDominatorTree> PostDominators { get; } = new("dir-post-dominators", static (function, _) => PostDominatorTree.Compute(function)) { Cfg = true };

  /// <summary>The natural loops and the irreducible regions, from the dominator tree.</summary>
  public static SubjectAnalysisKey<DirFunction, LoopInfo> Loops { get; } = new("dir-loops", static (_, manager) => LoopInfo.Compute(manager.Get(Dominators)), Dominators) { Cfg = true };

  /// <summary>The values live into and out of each block.</summary>
  public static SubjectAnalysisKey<DirFunction, Liveness> Liveness { get; } = new("dir-liveness", static (function, _) => Analysis.Liveness.Compute(function));

  /// <summary>A manager of the analyses of a function, every key registered.</summary>
  /// <param name="function">The function.</param>
  /// <returns>The manager.</returns>
  public static SubjectAnalysisManager<DirFunction> Manager(DirFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    var manager = new SubjectAnalysisManager<DirFunction>(function, function.Name);
    manager.Register(Dominators, PostDominators, Loops, Liveness);
    return manager;
  }

}
