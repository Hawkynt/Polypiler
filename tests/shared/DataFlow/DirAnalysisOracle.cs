using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;

namespace Polypiler.DataFlow.Testing;

/// <summary>
/// Random DIR graphs and the brute-force answers the analyses of #2211 are checked against: dominance and
/// post-dominance decided by searching every path with one block taken out, independent of the iterative
/// algorithms under test.
/// </summary>
public static class DirAnalysisOracle {

  /// <summary>
  /// A function of <paramref name="blocks"/> blocks with random edges: each block returns, traps, jumps,
  /// branches on the parameter <c>c</c> or switches on the parameter <c>x</c>, to blocks drawn at random,
  /// itself included. Some blocks are unreachable and some reach no exit.
  /// </summary>
  /// <param name="random">The source of the draws.</param>
  /// <param name="blocks">The number of blocks, the entry included.</param>
  /// <returns>The function.</returns>
  public static DirFunction Random(Random random, int blocks) {
    var function = new DirFunction("g", IrType.Void);
    var c = function.AddParameter(function.Entry, IrType.Bool, "c");
    var x = function.AddParameter(function.Entry, IrType.I32, "x");
    var all = new List<DirBlock> { function.Entry };
    for (var block = 1; block < blocks; ++block)
      all.Add(function.AddBlock("b" + block));

    DirEdge Any() => DirEdge.To(all[random.Next(blocks)]);
    foreach (var block in all)
      function.SetTerminator(block, random.Next(6) switch {
        0 => new DirReturn(null),
        1 => DirTrap.Instance,
        2 => new DirJump(Any()),
        3 or 4 => new DirBranch(c, Any(), Any()),
        _ => new DirSwitch(x, [.. Enumerable.Range(0, 1 + random.Next(3)).Select(label => new DirSwitchCase(label, Any()))], Any())
      });

    return function;
  }

  /// <summary>The successors of every block, as the edges of its terminator name them.</summary>
  /// <param name="function">The function.</param>
  /// <returns>The successors of each block, by index.</returns>
  public static int[][] Successors(DirFunction function)
    => [.. function.Blocks.Select(block => (function.TerminatorOf(block)?.Edges ?? []).Select(edge => edge.Target.Index).Distinct().ToArray())];

  /// <summary>Whether a search from <paramref name="from"/> that never enters <paramref name="avoiding"/> reaches a block of <paramref name="targets"/>.</summary>
  /// <param name="successors">The successors of every block.</param>
  /// <param name="from">The start, which counts as reached unless it is avoided.</param>
  /// <param name="targets">Whether each block is a target.</param>
  /// <param name="avoiding">The block taken out; -1 for none.</param>
  /// <returns><see langword="true"/> when it does.</returns>
  public static bool Reaches(int[][] successors, int from, Func<int, bool> targets, int avoiding = -1) {
    if (from == avoiding)
      return false;

    var seen = new bool[successors.Length];
    var pending = new Stack<int>([from]);
    seen[from] = true;
    while (pending.Count > 0) {
      var block = pending.Pop();
      if (targets(block))
        return true;
      foreach (var next in successors[block].Where(next => next != avoiding && !seen[next])) {
        seen[next] = true;
        pending.Push(next);
      }
    }

    return false;
  }

  /// <summary>Whether <paramref name="dominator"/> lies on every path from the entry to <paramref name="block"/>; nothing dominates an unreachable block.</summary>
  /// <param name="successors">The successors of every block.</param>
  /// <param name="dominator">The candidate.</param>
  /// <param name="block">The block.</param>
  /// <returns><see langword="true"/> when it does.</returns>
  public static bool Dominates(int[][] successors, int dominator, int block)
    => Reaches(successors, 0, target => target == block) && Reaches(successors, 0, target => target == dominator)
      && (dominator == block || !Reaches(successors, 0, target => target == block, dominator));

  /// <summary>The immediate dominator of every block by brute force: of its strict dominators, the one every other dominates; -1 for the entry and for an unreachable block.</summary>
  /// <param name="successors">The successors of every block.</param>
  /// <returns>The immediate dominator of each block, by index.</returns>
  public static int[] ImmediateDominators(int[][] successors) {
    var count = successors.Length;
    var dominators = Enumerable.Range(0, count).Select(block => Enumerable.Range(0, count).Where(candidate => candidate != block && Dominates(successors, candidate, block)).ToList()).ToList();
    return [.. Enumerable.Range(0, count).Select(block => dominators[block].Where(candidate => dominators[block].All(other => other == candidate || Dominates(successors, other, candidate))).DefaultIfEmpty(-1).Single())];
  }

  /// <summary>
  /// Whether every future of <paramref name="block"/> passes <paramref name="candidate"/>: a future ends at
  /// a block without successors or enters a block that reaches none, as <c>PostDominatorTree</c> defines it.
  /// </summary>
  /// <param name="successors">The successors of every block.</param>
  /// <param name="candidate">The candidate.</param>
  /// <param name="block">The block.</param>
  /// <returns><see langword="true"/> when it does; <see langword="false"/> when either block is unreachable.</returns>
  public static bool PostDominates(int[][] successors, int candidate, int block) {
    if (!Reaches(successors, 0, target => target == block) || !Reaches(successors, 0, target => target == candidate))
      return false;

    bool Exit(int target) => successors[target].Length == 0;
    bool End(int target) => Exit(target) || !Reaches(successors, target, Exit);
    return candidate == block || !Reaches(successors, block, End, candidate);
  }

}
