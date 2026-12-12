using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.DataFlow.Analysis;

/// <summary>
/// The post-dominator tree of a DIR function and its post-dominance frontiers (#2211), converted from
/// PB-Compiler's <c>IrPostDominators</c>: ordinary dominance (Cooper, Harvey and Kennedy) on the reversed
/// graph of the blocks the entry reaches, rooted at a virtual exit. The exits - blocks ending in a return,
/// a trap or an indirect jump whose targets are unknown - are its children, and so is every block that
/// reaches no exit, so that a path into an endless region is never taken for the one future of a branch.
/// </summary>
public sealed class PostDominatorTree {

  private const int Virtual = 0;

  private readonly DirGraph _graph;
  private readonly int[] _node;
  private readonly int[] _block;
  private readonly bool[] _reachesExit;
  private readonly bool[] _root;
  private readonly int[] _idom;
  private readonly HashSet<int>[] _frontiers;
  private readonly int[] _roots;

  private PostDominatorTree(DirGraph graph) {
    this._graph = graph;
    var exits = graph.ReversePostorder.Where(block => graph.Successors[block].Length == 0).Order().ToArray();
    this.Exits = [.. exits.Select(block => new DirBlock(block))];

    this._reachesExit = new bool[graph.Count];
    var pending = new Stack<int>(exits);
    while (pending.Count > 0) {
      var block = pending.Pop();
      if (this._reachesExit[block])
        continue;
      this._reachesExit[block] = true;
      foreach (var predecessor in graph.Predecessors[block])
        if (graph.Reachable[predecessor])
          pending.Push(predecessor);
    }

    this._root = new bool[graph.Count];
    foreach (var block in graph.ReversePostorder)
      this._root[block] = graph.Successors[block].Length == 0 || graph.Unresolved[block] || !this._reachesExit[block];

    // Node 0 is the virtual exit; the reachable blocks follow in block order.
    this._node = Enumerable.Repeat(-1, graph.Count).ToArray();
    var blocks = new List<int> { -1 };
    for (var block = 0; block < graph.Count; ++block)
      if (graph.Reachable[block]) {
        this._node[block] = blocks.Count;
        blocks.Add(block);
      }
    this._block = [.. blocks];
    this._roots = [.. blocks.Skip(1).Where(block => this._root[block]).Select(block => this._node[block])];

    var reversePostorder = this.Order();
    var order = Enumerable.Repeat(-1, this._block.Length).ToArray();
    for (var index = 0; index < reversePostorder.Count; ++index)
      order[reversePostorder[index]] = index;

    this._idom = Enumerable.Repeat(-1, this._block.Length).ToArray();
    this._idom[Virtual] = Virtual;
    // As in DominatorTree, every node after the virtual exit has a reversed predecessor with a dominator already.
    for (var changed = true; changed;) {
      changed = false;
      foreach (var node in reversePostorder.Skip(1)) {
        var candidate = -1;
        foreach (var predecessor in this.ReversedPredecessors(node))
          if (this._idom[predecessor] >= 0)
            candidate = candidate < 0 ? predecessor : this.Intersect(predecessor, candidate, order);

        if (this._idom[node] != candidate) {
          this._idom[node] = candidate;
          changed = true;
        }
      }
    }

    this._frontiers = new HashSet<int>[graph.Count];
    for (var block = 0; block < graph.Count; ++block)
      this._frontiers[block] = [];
    for (var node = 1; node < this._block.Length; ++node) {
      var predecessors = this.ReversedPredecessors(node).ToList();
      if (predecessors.Count < 2)
        continue;

      foreach (var predecessor in predecessors)
        for (var runner = predecessor; runner != this._idom[node] && runner != Virtual; runner = this._idom[runner])
          this._frontiers[this._block[runner]].Add(this._block[node]);
    }
  }

  /// <summary>Computes the post-dominator tree of a function.</summary>
  /// <param name="function">The function.</param>
  /// <returns>The tree.</returns>
  public static PostDominatorTree Compute(DirFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    return new(new DirGraph(function));
  }

  /// <summary>The blocks the entry reaches that leave the graph: by a return, a trap or an indirect jump whose targets are unknown.</summary>
  public IReadOnlyList<DirBlock> Exits { get; }

  /// <summary>Whether the entry reaches a block.</summary>
  /// <param name="block">The block.</param>
  /// <returns><see langword="true"/> when it does.</returns>
  public bool IsReachable(DirBlock block) => this._graph.Reachable[this.Check(block)];

  /// <summary>Whether some path from a block ends the function.</summary>
  /// <param name="block">The block.</param>
  /// <returns><see langword="true"/> when one does.</returns>
  public bool CanReachExit(DirBlock block) => this._reachesExit[this.Check(block)];

  /// <summary>The immediate post-dominator of a block: the closest block every path from it to an exit passes.</summary>
  /// <param name="block">The block.</param>
  /// <returns>The block; <see langword="null"/> when the block is unreachable or only the virtual exit post-dominates it, as for an exit or a branch to two exits.</returns>
  public DirBlock? ImmediatePostDominatorOf(DirBlock block) {
    var node = this._node[this.Check(block)];
    return node < 0 || this._idom[node] <= Virtual ? null : new DirBlock(this._block[this._idom[node]]);
  }

  /// <summary>Whether every future of <paramref name="block"/> passes through <paramref name="candidate"/>; a block post-dominates itself.</summary>
  /// <param name="candidate">The candidate post-dominator.</param>
  /// <param name="block">The block.</param>
  /// <returns><see langword="true"/> when it does; <see langword="false"/> when either block is unreachable.</returns>
  public bool PostDominates(DirBlock candidate, DirBlock block) {
    var (target, node) = (this._node[this.Check(candidate)], this._node[this.Check(block)]);
    if (target < 0 || node < 0)
      return false;

    for (; node != Virtual; node = this._idom[node])
      if (node == target)
        return true;

    return false;
  }

  /// <summary>The post-dominance frontier of a block: the branches whose futures it decides between.</summary>
  /// <param name="block">The block.</param>
  /// <returns>The frontier, in block order.</returns>
  public IReadOnlyList<DirBlock> FrontierOf(DirBlock block) => [.. this._frontiers[this.Check(block)].Order().Select(member => new DirBlock(member))];

  private List<int> Order() {
    var postorder = new List<int>();
    var visited = new bool[this._block.Length];
    var stack = new Stack<(int Node, int Next)>();
    visited[Virtual] = true;
    stack.Push((Virtual, 0));
    while (stack.Count > 0) {
      var (node, next) = stack.Pop();
      var successors = this.ReversedSuccessors(node);
      if (next < successors.Count) {
        stack.Push((node, next + 1));
        var successor = successors[next];
        if (!visited[successor]) {
          visited[successor] = true;
          stack.Push((successor, 0));
        }
      } else {
        postorder.Add(node);
      }
    }

    postorder.Reverse();
    return postorder;
  }

  /// <summary>Successors in the reversed graph: the roots for the virtual exit, the reachable predecessors for a block.</summary>
  private List<int> ReversedSuccessors(int node)
    => node == Virtual
      ? [.. this._roots]
      : [.. this._graph.Predecessors[this._block[node]].Where(block => this._node[block] >= 0).Select(block => this._node[block])];

  /// <summary>Predecessors in the reversed graph: the successors of a block, and the virtual exit for a root.</summary>
  private IEnumerable<int> ReversedPredecessors(int node) {
    var block = this._block[node];
    foreach (var successor in this._graph.Successors[block])
      yield return this._node[successor];
    if (this._root[block])
      yield return Virtual;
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
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(block.Index, this._graph.Count, nameof(block));
    return block.Index;
  }

}
