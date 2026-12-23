using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.DataFlow.Analysis;

/// <summary>
/// The natural loops of a DIR function and its irreducible regions (#2211). The loops are converted from
/// PB-Compiler's <c>IrLoopAnalysis</c>: each back edge - an edge to a block that dominates its source -
/// names a header, the loop is every block that reaches the source without passing the header, and loops
/// nest by containment. A cycle with no such header is not a loop: with the back edges taken out the
/// graph still has it, and each strongly connected component of more than one block that remains is
/// marked as an irreducible region.
/// </summary>
public sealed class LoopInfo {

  private readonly int[] _innermost;
  private readonly int[] _region;

  private LoopInfo(DominatorTree dominators) {
    var graph = dominators.Graph;
    var order = Enumerable.Repeat(-1, graph.Count).ToArray();
    for (var index = 0; index < graph.ReversePostorder.Length; ++index)
      order[graph.ReversePostorder[index]] = index;

    var bodies = new Dictionary<int, HashSet<int>>();
    foreach (var source in graph.ReversePostorder)
      foreach (var header in graph.Successors[source]) {
        if (!dominators.Dominates(new DirBlock(header), new DirBlock(source)))
          continue;

        if (!bodies.TryGetValue(header, out var body))
          bodies[header] = body = [header];

        var work = new Stack<int>();
        work.Push(source);
        while (work.Count > 0) {
          var block = work.Pop();
          if (!body.Add(block))
            continue;
          foreach (var predecessor in graph.Predecessors[block])
            if (graph.Reachable[predecessor])
              work.Push(predecessor);
        }
      }

    var loops = bodies.OrderBy(pair => order[pair.Key]).Select(pair => new Loop(pair.Key, pair.Value, graph)).ToList();
    foreach (var loop in loops) {
      var parent = loops.Where(candidate => candidate != loop && candidate.Count > loop.Count && candidate.Members.IsSupersetOf(loop.Members))
        .OrderBy(candidate => candidate.Count).FirstOrDefault();
      loop.Parent = parent;
      parent?.Nested.Add(loop);
    }

    this._innermost = Enumerable.Repeat(-1, graph.Count).ToArray();
    foreach (var (loop, index) in loops.Select((loop, index) => (loop, index)).OrderByDescending(pair => pair.loop.Count))
      foreach (var block in loop.Members)
        this._innermost[block] = index;

    this.Loops = loops;
    this.TopLevelLoops = [.. loops.Where(loop => loop.Parent is null)];
    (this.IrreducibleRegions, this._region) = Irreducible(dominators, order);
  }

  /// <summary>Computes the loops of a function.</summary>
  /// <param name="function">The function.</param>
  /// <returns>The loops.</returns>
  public static LoopInfo Compute(DirFunction function) => Compute(DominatorTree.Compute(function));

  /// <summary>Computes the loops of a function from its dominator tree.</summary>
  /// <param name="dominators">The dominator tree of the function.</param>
  /// <returns>The loops.</returns>
  public static LoopInfo Compute(DominatorTree dominators) {
    ArgumentNullException.ThrowIfNull(dominators);
    return new(dominators);
  }

  /// <summary>Every natural loop, in the reverse postorder of its header.</summary>
  public IReadOnlyList<Loop> Loops { get; }

  /// <summary>The loops no other loop contains.</summary>
  public IReadOnlyList<Loop> TopLevelLoops { get; }

  /// <summary>The irreducible regions: cycles entered at more than one block, each a set of blocks, in the order of their first block.</summary>
  public IReadOnlyList<IReadOnlySet<DirBlock>> IrreducibleRegions { get; }

  /// <summary>The innermost natural loop that contains a block.</summary>
  /// <param name="block">The block.</param>
  /// <returns>The loop; <see langword="null"/> when no loop contains the block.</returns>
  public Loop? LoopOf(DirBlock block) => this.Check(block) is var index && this._innermost[index] >= 0 ? this.Loops[this._innermost[index]] : null;

  /// <summary>How many natural loops contain a block.</summary>
  /// <param name="block">The block.</param>
  /// <returns>The depth; 0 outside every loop.</returns>
  public int DepthOf(DirBlock block) => this.LoopOf(block)?.Depth ?? 0;

  /// <summary>Whether a block lies in an irreducible region.</summary>
  /// <param name="block">The block.</param>
  /// <returns><see langword="true"/> when it does.</returns>
  public bool IsIrreducible(DirBlock block) => this._region[this.Check(block)] >= 0;

  /// <summary>
  /// The strongly connected components (Tarjan) of the reachable graph without its back edges: every one
  /// of more than one block is a cycle no header dominates.
  /// </summary>
  private static (IReadOnlyList<IReadOnlySet<DirBlock>> Regions, int[] Region) Irreducible(DominatorTree dominators, int[] order) {
    var graph = dominators.Graph;
    var forward = graph.Successors.Select((successors, source) => successors.Where(target => !dominators.Dominates(new DirBlock(target), new DirBlock(source))).ToArray()).ToArray();
    var (index, low, onStack) = (new int[graph.Count], new int[graph.Count], new bool[graph.Count]);
    Array.Fill(index, -1);
    var (stack, components, clock) = (new Stack<int>(), new List<List<int>>(), 0);
    foreach (var start in graph.ReversePostorder) {
      if (index[start] >= 0)
        continue;

      var frames = new Stack<(int Block, int Next)>();
      frames.Push((start, 0));
      index[start] = low[start] = clock++;
      stack.Push(start);
      onStack[start] = true;
      while (frames.Count > 0) {
        var (block, next) = frames.Pop();
        if (next < forward[block].Length) {
          frames.Push((block, next + 1));
          var target = forward[block][next];
          if (index[target] < 0) {
            index[target] = low[target] = clock++;
            stack.Push(target);
            onStack[target] = true;
            frames.Push((target, 0));
          } else if (onStack[target]) {
            low[block] = Math.Min(low[block], index[target]);
          }

          continue;
        }

        if (frames.Count > 0)
          low[frames.Peek().Block] = Math.Min(low[frames.Peek().Block], low[block]);
        if (low[block] != index[block])
          continue;

        var component = new List<int>();
        int member;
        do {
          member = stack.Pop();
          onStack[member] = false;
          component.Add(member);
        } while (member != block);
        if (component.Count > 1)
          components.Add(component);
      }
    }

    var region = Enumerable.Repeat(-1, graph.Count).ToArray();
    var regions = components.OrderBy(component => component.Min(block => order[block])).ToList();
    for (var at = 0; at < regions.Count; ++at)
      foreach (var block in regions[at])
        region[block] = at;

    return ([.. regions.Select(component => (IReadOnlySet<DirBlock>)component.Select(block => new DirBlock(block)).ToHashSet())], region);
  }

  private int Check(DirBlock block) {
    ArgumentOutOfRangeException.ThrowIfNegative(block.Index, nameof(block));
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(block.Index, this._innermost.Length, nameof(block));
    return block.Index;
  }

  /// <summary>One natural loop: its header, its blocks and how it nests.</summary>
  public sealed class Loop {

    internal Loop(int header, HashSet<int> members, DirGraph graph) {
      this.Header = new DirBlock(header);
      this.Members = members;
      var sorted = members.Order().ToList();
      this.Blocks = sorted.Select(block => new DirBlock(block)).ToHashSet();
      this.Latches = [.. sorted.Where(block => graph.Successors[block].Contains(header)).Select(block => new DirBlock(block))];
      this.EnteringBlocks = [.. graph.Predecessors[header].Where(block => graph.Reachable[block] && !members.Contains(block)).Order().Select(block => new DirBlock(block))];
      this.ExitingBlocks = [.. sorted.Where(block => graph.Successors[block].Any(successor => !members.Contains(successor))).Select(block => new DirBlock(block))];
      this.ExitBlocks = [.. sorted.SelectMany(block => graph.Successors[block]).Where(successor => !members.Contains(successor)).Distinct().Order().Select(block => new DirBlock(block))];
    }

    /// <summary>The one block through which the loop is entered, which dominates every block of it.</summary>
    public DirBlock Header { get; }

    /// <summary>The blocks of the loop, those of nested loops included.</summary>
    public IReadOnlySet<DirBlock> Blocks { get; }

    /// <summary>The loop that most closely contains this one; <see langword="null"/> for a top-level loop.</summary>
    public Loop? Parent { get; internal set; }

    /// <summary>The loops directly nested in this one, in the reverse postorder of their headers.</summary>
    public IReadOnlyList<Loop> SubLoops => this.Nested;

    /// <summary>The nesting depth: 1 for a top-level loop.</summary>
    public int Depth => this.Parent is null ? 1 : this.Parent.Depth + 1;

    /// <summary>The blocks of the loop with an edge back to the header, in block order.</summary>
    public IReadOnlyList<DirBlock> Latches { get; }

    /// <summary>The reachable blocks outside the loop with an edge to the header, in block order.</summary>
    public IReadOnlyList<DirBlock> EnteringBlocks { get; }

    /// <summary>The blocks of the loop with an edge out of it, in block order.</summary>
    public IReadOnlyList<DirBlock> ExitingBlocks { get; }

    /// <summary>The blocks outside the loop that an edge out of it reaches, in block order.</summary>
    public IReadOnlyList<DirBlock> ExitBlocks { get; }

    /// <summary>Whether a block belongs to the loop, nested loops included.</summary>
    /// <param name="block">The block.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool Contains(DirBlock block) => this.Blocks.Contains(block);

    internal HashSet<int> Members { get; }

    internal List<Loop> Nested { get; } = [];

    internal int Count => this.Members.Count;

  }

}
