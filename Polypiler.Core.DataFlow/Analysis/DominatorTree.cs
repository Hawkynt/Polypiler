using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.DataFlow.Analysis;

/// <summary>
/// The dominator tree of a DIR function (#2211): block <c>a</c> dominates block <c>b</c> when every path from
/// the entry to <c>b</c> passes through <c>a</c>. Computed by the iterative algorithm of Cooper, Harvey and
/// Kennedy ("A Simple, Fast Dominance Algorithm", 2001) over the reverse postorder, with the dominance
/// frontiers of the same paper. A block the entry does not reach has no dominator and dominates nothing.
/// </summary>
public sealed class DominatorTree {

  private readonly int[] _idom;
  private readonly int[][] _children;
  private readonly int[] _enter;
  private readonly int[] _leave;
  private HashSet<int>[]? _frontiers;

  private DominatorTree(DirGraph graph) {
    this.Graph = graph;
    var count = graph.Count;
    var order = Enumerable.Repeat(-1, count).ToArray();
    for (var index = 0; index < graph.ReversePostorder.Length; ++index)
      order[graph.ReversePostorder[index]] = index;

    this._idom = Enumerable.Repeat(-1, count).ToArray();
    this._idom[0] = 0;

    // In reverse postorder a block comes after the block a depth-first search reached it from, so every
    // block after the entry has a predecessor with a dominator already when its turn comes.
    for (var changed = true; changed;) {
      changed = false;
      foreach (var block in graph.ReversePostorder.Skip(1)) {
        var candidate = -1;
        foreach (var predecessor in graph.Predecessors[block])
          if (this._idom[predecessor] >= 0)
            candidate = candidate < 0 ? predecessor : this.Intersect(predecessor, candidate, order);

        if (this._idom[block] != candidate) {
          this._idom[block] = candidate;
          changed = true;
        }
      }
    }

    var children = new List<int>[count];
    for (var block = 0; block < count; ++block)
      children[block] = [];
    foreach (var block in graph.ReversePostorder.Skip(1))
      children[this._idom[block]].Add(block);
    this._children = [.. children.Select(list => list.ToArray())];

    // Numbers the tree depth-first: a dominates b exactly when b's interval lies within a's.
    this._enter = new int[count];
    this._leave = new int[count];
    var clock = 0;
    var stack = new Stack<(int Block, int Next)>();
    stack.Push((0, 0));
    this._enter[0] = clock++;
    while (stack.Count > 0) {
      var (block, next) = stack.Pop();
      if (next < this._children[block].Length) {
        stack.Push((block, next + 1));
        var child = this._children[block][next];
        this._enter[child] = clock++;
        stack.Push((child, 0));
      } else {
        this._leave[block] = clock++;
      }
    }
  }

  /// <summary>Computes the dominator tree of a function.</summary>
  /// <param name="function">The function.</param>
  /// <returns>The tree.</returns>
  public static DominatorTree Compute(DirFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    return new(new DirGraph(function));
  }

  /// <summary>The blocks the entry reaches, in reverse postorder: every block after its immediate dominator.</summary>
  public IReadOnlyList<DirBlock> ReversePostorder => [.. this.Graph.ReversePostorder.Select(block => new DirBlock(block))];

  internal DirGraph Graph { get; }

  /// <summary>Whether the entry reaches a block.</summary>
  /// <param name="block">The block.</param>
  /// <returns><see langword="true"/> when it does.</returns>
  public bool IsReachable(DirBlock block) => this.Graph.Reachable[this.Check(block)];

  /// <summary>The immediate dominator of a block: the closest of its strict dominators.</summary>
  /// <param name="block">The block.</param>
  /// <returns>The immediate dominator; <see langword="null"/> for the entry and for a block the entry does not reach.</returns>
  public DirBlock? ImmediateDominatorOf(DirBlock block) {
    var index = this.Check(block);
    return index == 0 || this._idom[index] < 0 ? null : new DirBlock(this._idom[index]);
  }

  /// <summary>Whether every path from the entry to <paramref name="block"/> passes through <paramref name="dominator"/>; a block dominates itself.</summary>
  /// <param name="dominator">The candidate dominator.</param>
  /// <param name="block">The block.</param>
  /// <returns><see langword="true"/> when it does; <see langword="false"/> when either block is unreachable.</returns>
  public bool Dominates(DirBlock dominator, DirBlock block) {
    var (outer, inner) = (this.Check(dominator), this.Check(block));
    return this.Graph.Reachable[outer] && this.Graph.Reachable[inner]
      && this._enter[outer] <= this._enter[inner] && this._leave[inner] <= this._leave[outer];
  }

  /// <summary>Whether <paramref name="dominator"/> dominates <paramref name="block"/> and is another block.</summary>
  /// <param name="dominator">The candidate dominator.</param>
  /// <param name="block">The block.</param>
  /// <returns><see langword="true"/> when it does.</returns>
  public bool StrictlyDominates(DirBlock dominator, DirBlock block) => dominator != block && this.Dominates(dominator, block);

  /// <summary>The blocks a block immediately dominates, in reverse postorder.</summary>
  /// <param name="block">The block.</param>
  /// <returns>Its children in the tree.</returns>
  public IReadOnlyList<DirBlock> ChildrenOf(DirBlock block) => [.. this._children[this.Check(block)].Select(child => new DirBlock(child))];

  /// <summary>
  /// The dominance frontier of a block: the blocks where its dominance ends, each with a predecessor the
  /// block dominates while not strictly dominating the block itself.
  /// </summary>
  /// <param name="block">The block.</param>
  /// <returns>The frontier, in block order.</returns>
  public IReadOnlyList<DirBlock> FrontierOf(DirBlock block) {
    var index = this.Check(block);
    this._frontiers ??= this.Frontiers();
    return [.. this._frontiers[index].Order().Select(member => new DirBlock(member))];
  }

  private HashSet<int>[] Frontiers() {
    var frontiers = new HashSet<int>[this.Graph.Count];
    for (var block = 0; block < frontiers.Length; ++block)
      frontiers[block] = [];

    foreach (var block in this.Graph.ReversePostorder) {
      var predecessors = this.Graph.Predecessors[block].Where(predecessor => this.Graph.Reachable[predecessor]).ToList();
      if (predecessors.Count < 2 && !(block == 0 && predecessors.Count > 0))
        continue;

      // The entry has no immediate dominator: a walk from a predecessor of it climbs to the root, the entry included.
      var stop = block == 0 ? -1 : this._idom[block];
      foreach (var predecessor in predecessors)
        for (var runner = predecessor; runner != stop; runner = this._idom[runner]) {
          frontiers[runner].Add(block);
          if (runner == 0)
            break;
        }
    }

    return frontiers;
  }

  private int Intersect(int left, int right, int[] order) {
    while (left != right) {
      while (order[left] > order[right])
        left = this._idom[left];
      while (order[right] > order[left])
        right = this._idom[right];
    }

    return left;
  }

  private int Check(DirBlock block) {
    ArgumentOutOfRangeException.ThrowIfNegative(block.Index, nameof(block));
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(block.Index, this.Graph.Count, nameof(block));
    return block.Index;
  }

}
