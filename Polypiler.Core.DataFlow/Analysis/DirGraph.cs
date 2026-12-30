using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.DataFlow.Analysis;

/// <summary>
/// The control-flow graph of a DIR function as block numbers: the distinct successors and predecessors of
/// each block, which blocks the entry reaches, and their reverse postorder. A block without a terminator yet
/// has no successors; an unresolved indirect jump has none either and is marked, as its futures are unknown.
/// </summary>
internal sealed class DirGraph {

  public DirGraph(DirFunction function) {
    this.Count = function.Blocks.Count;
    var successors = new List<int>[this.Count];
    var predecessors = new List<int>[this.Count];
    this.Unresolved = new bool[this.Count];
    for (var block = 0; block < this.Count; ++block) {
      successors[block] = [];
      predecessors[block] = [];
    }

    for (var block = 0; block < this.Count; ++block) {
      var terminator = function.TerminatorOf(new DirBlock(block));
      this.Unresolved[block] = terminator is DirIndirectJump { IsUnresolved: true };
      foreach (var target in (terminator?.Edges ?? []).Select(edge => edge.Target.Index).Distinct()) {
        successors[block].Add(target);
        predecessors[target].Add(block);
      }
    }

    this.Successors = [.. successors.Select(list => list.ToArray())];
    this.Predecessors = [.. predecessors.Select(list => list.ToArray())];
    this.ReversePostorder = this.Order();
    this.Reachable = new bool[this.Count];
    foreach (var block in this.ReversePostorder)
      this.Reachable[block] = true;
  }

  /// <summary>The number of blocks.</summary>
  public int Count { get; }

  /// <summary>The distinct successors of each block, in the order of its edges.</summary>
  public int[][] Successors { get; }

  /// <summary>The distinct predecessors of each block.</summary>
  public int[][] Predecessors { get; }

  /// <summary>Whether a block ends in an indirect jump whose targets are unknown.</summary>
  public bool[] Unresolved { get; }

  /// <summary>Whether the entry reaches a block.</summary>
  public bool[] Reachable { get; }

  /// <summary>The blocks the entry reaches, in reverse postorder; the entry first.</summary>
  public int[] ReversePostorder { get; }

  private int[] Order() {
    var postorder = new List<int>(this.Count);
    var visited = new bool[this.Count];
    var stack = new Stack<(int Block, int Next)>();
    visited[0] = true;
    stack.Push((0, 0));
    while (stack.Count > 0) {
      var (block, next) = stack.Pop();
      if (next < this.Successors[block].Length) {
        stack.Push((block, next + 1));
        var successor = this.Successors[block][next];
        if (!visited[successor]) {
          visited[successor] = true;
          stack.Push((successor, 0));
        }
      } else {
        postorder.Add(block);
      }
    }

    postorder.Reverse();
    return [.. postorder];
  }

}
