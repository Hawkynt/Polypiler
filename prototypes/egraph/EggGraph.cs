using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Prototypes.EGraph;

/// <summary>Why a saturation run stopped.</summary>
public enum Stop { Saturated, WorkBudget, NodeLimit, IterationLimit }

/// <summary>
/// Option 1: an egg-style e-graph (Willsey et al., POPL 2021; egraphs-good/egg, MIT, converted in
/// outline): union-find over class ids, hash-consing of canonical nodes, rewrites applied in rounds
/// (all matches of a round first, then all unions), and rebuilding that restores congruence after each
/// round. Every node looked at, added, merged or repaired costs one work unit.
/// </summary>
public sealed class EggGraph : IGraph {
  private readonly List<int> _parent = [];
  private readonly Dictionary<string, int> _memo = new(StringComparer.Ordinal);
  private readonly SortedDictionary<int, List<ENode>> _classes = [];

  public long Work { get; set; }
  public int NodeCount => this._memo.Count;
  public int ClassCount => this._classes.Count;
  public int Iterations { get; private set; }

  public int Find(int a) {
    while (this._parent[a] != a) {
      this._parent[a] = this._parent[this._parent[a]];
      a = this._parent[a];
    }
    return a;
  }

  public bool Same(int a, int b) => this.Find(a) == this.Find(b);

  public IEnumerable<ENode> NodesOf(int cls) => this._classes[this.Find(cls)];

  private ENode Canonical(ENode n) => n.Kids.Length == 0 ? n : n with { Kids = [.. n.Kids.Select(this.Find)] };

  public int Add(ENode node) {
    ++this.Work;
    node = this.Canonical(node);
    if (this._memo.TryGetValue(node.Key, out var id))
      return this.Find(id);
    id = this._parent.Count;
    this._parent.Add(id);
    this._memo[node.Key] = id;
    this._classes[id] = [node];
    return id;
  }

  public int AddTerm(Term t) => t.Op == "@" ? this.Find((int)t.Value) : this.Add(new ENode(t.Op, t.Type, t.Value, [.. t.Kids.Select(this.AddTerm)]));

  /// <summary>Merges two classes; the smaller id stays the root, so the result does not depend on hashing.</summary>
  public bool Union(int a, int b) {
    ++this.Work;
    a = this.Find(a);
    b = this.Find(b);
    if (a == b)
      return false;
    if (b < a)
      (a, b) = (b, a);
    this._parent[b] = a;
    this._classes[a].AddRange(this._classes[b]);
    this._classes.Remove(b);
    return true;
  }

  /// <summary>Restores the invariants: every node canonical and once in the memo, congruent classes merged.</summary>
  public void Rebuild() {
    bool merged;
    do {
      merged = false;
      this._memo.Clear();
      foreach (var cls in this._classes.Keys.ToList()) {
        if (!this._classes.ContainsKey(cls))
          continue;
        var nodes = new List<ENode>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in this._classes[cls]) {
          ++this.Work;
          var c = this.Canonical(n);
          if (seen.Add(c.Key))
            nodes.Add(c);
        }
        this._classes[cls] = nodes;
        foreach (var n in nodes) {
          if (this._memo.TryGetValue(n.Key, out var other) && this.Find(other) != this.Find(cls))
            merged |= this.Union(other, cls);
          else
            this._memo[n.Key] = this.Find(cls);
        }
      }
    } while (merged);
  }

  /// <summary>Runs the rules to saturation or until a limit; the limits are counted, never timed.</summary>
  public Stop Run(IReadOnlyList<Rule> rules, long workBudget, int nodeLimit, int iterationLimit) {
    for (this.Iterations = 0; this.Iterations < iterationLimit; ++this.Iterations) {
      var matches = new List<(int Class, Term Term)>();
      foreach (var cls in this._classes.Keys.ToList())
        foreach (var node in this._classes[cls].ToList())
          foreach (var rule in rules) {
            foreach (var t in rule.Apply(this, node))
              matches.Add((cls, t));
            if (this.Work > workBudget)
              return Stop.WorkBudget;
          }

      var changed = false;
      foreach (var (cls, t) in matches) {
        changed |= this.Union(cls, this.AddTerm(t));
        if (this.NodeCount > nodeLimit)
          return Stop.NodeLimit;
      }
      this.Rebuild();
      if (this.Work > workBudget)
        return Stop.WorkBudget;
      if (!changed)
        return Stop.Saturated;
    }
    return Stop.IterationLimit;
  }

  public IEnumerable<int> Classes => this._classes.Keys;
}
