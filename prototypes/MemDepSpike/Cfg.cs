using System.Collections.Generic;
using System.Linq;
using DirSpike;

namespace MemDepSpike;

/// <summary>
/// The control-flow graph of a DIR function: successors, reverse postorder, immediate dominators (Cooper, Harvey and
/// Kennedy, "A Simple, Fast Dominance Algorithm") and dominance frontiers. Block 0 is the entry.
/// </summary>
public sealed class Cfg {

  public readonly int Count;
  public readonly List<int>[] Succ;
  public readonly List<int>[] Pred;
  public readonly int[] Rpo;
  public readonly int[] Idom;
  public readonly bool[] Reachable;
  public readonly HashSet<int>[] Frontier;

  public Cfg(IDirForm form) {
    this.Count = form.BlockCount;
    this.Succ = new List<int>[this.Count];
    this.Pred = new List<int>[this.Count];
    for (var b = 0; b < this.Count; ++b)
      (this.Succ[b], this.Pred[b]) = ([], []);
    for (var b = 0; b < this.Count; ++b)
      foreach (var edge in form.Terminator(b).Edges) {
        this.Succ[b].Add(edge.Target);
        this.Pred[edge.Target].Add(b);
      }

    // Reverse postorder from the entry, iteratively.
    this.Reachable = new bool[this.Count];
    var post = new List<int>();
    var stack = new Stack<(int Block, int Next)>();
    stack.Push((0, 0));
    this.Reachable[0] = true;
    while (stack.Count > 0) {
      var (block, next) = stack.Pop();
      if (next < this.Succ[block].Count) {
        stack.Push((block, next + 1));
        var succ = this.Succ[block][next];
        if (!this.Reachable[succ]) {
          this.Reachable[succ] = true;
          stack.Push((succ, 0));
        }
      } else {
        post.Add(block);
      }
    }
    post.Reverse();
    this.Rpo = [.. post];
    var order = new int[this.Count];
    for (var i = 0; i < this.Rpo.Length; ++i)
      order[this.Rpo[i]] = i;

    this.Idom = Enumerable.Repeat(-1, this.Count).ToArray();
    this.Idom[0] = 0;
    for (var changed = true; changed;) {
      changed = false;
      foreach (var b in this.Rpo.Skip(1)) {
        var idom = -1;
        foreach (var p in this.Pred[b]) {
          if (this.Idom[p] < 0)
            continue;
          idom = idom < 0 ? p : Intersect(p, idom);
        }
        if (idom != this.Idom[b]) {
          this.Idom[b] = idom;
          changed = true;
        }
      }
    }

    int Intersect(int a, int c) {
      while (a != c) {
        while (order[a] > order[c])
          a = this.Idom[a];
        while (order[c] > order[a])
          c = this.Idom[c];
      }
      return a;
    }

    this.Frontier = new HashSet<int>[this.Count];
    for (var b = 0; b < this.Count; ++b)
      this.Frontier[b] = [];
    foreach (var b in this.Rpo) {
      var preds = this.Pred[b].Where(p => this.Reachable[p]).Distinct().ToList();
      if (preds.Count < 2)
        continue;
      foreach (var p in preds)
        for (var runner = p; runner != this.Idom[b]; runner = this.Idom[runner])
          this.Frontier[runner].Add(b);
    }
  }

  /// <summary>The iterated dominance frontier of a set of blocks.</summary>
  public HashSet<int> IteratedFrontier(IEnumerable<int> blocks) {
    var result = new HashSet<int>();
    var work = new Stack<int>(blocks);
    var seen = new HashSet<int>(work);
    while (work.Count > 0)
      foreach (var f in this.Frontier[work.Pop()])
        if (result.Add(f) && seen.Add(f))
          work.Push(f);
    return result;
  }

  /// <summary>The blocks a value of a resource is live into: those that touch it, and those from which one is reached.</summary>
  public bool[] LiveIn(IEnumerable<int> touching) {
    var live = new bool[this.Count];
    var work = new Stack<int>();
    foreach (var b in touching)
      if (!live[b]) {
        live[b] = true;
        work.Push(b);
      }
    while (work.Count > 0)
      foreach (var p in this.Pred[work.Pop()])
        if (!live[p]) {
          live[p] = true;
          work.Push(p);
        }
    return live;
  }
}
