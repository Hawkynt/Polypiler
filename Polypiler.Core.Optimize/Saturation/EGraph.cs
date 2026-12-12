using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Optimize.Saturation;

/// <summary>Why a saturation run stopped.</summary>
public enum SaturationStop {

  /// <summary>A round of every rewrite added nothing new: the graph holds every form the rewrites reach.</summary>
  Saturated,

  /// <summary>The work units of the run reached its budget.</summary>
  Budget,

  /// <summary>The graph reached its most e-nodes.</summary>
  NodeLimit,

  /// <summary>The run reached its most rounds.</summary>
  IterationLimit

}

/// <summary>
/// An e-graph after egg (Willsey et al., "egg: Fast and Extensible Equality Saturation", POPL 2021;
/// <c>egraphs-good/egg</c>, MIT, converted to C#): a union-find over class ids, hash-consing of
/// canonical nodes, and rewrites applied in rounds - every match of a round is found first, then every
/// union is made - with rebuilding after each round, which restores congruence (ADR 0304).
/// <para>
/// Nothing depends on hashing: the classes are kept ordered by id, the smaller id stays the root of a
/// union, the nodes of a class keep the order they came in, and the matches are applied in class, node and
/// rewrite order, so a graph grows the same way on every machine. Every node looked at, added, merged or
/// repaired costs one work unit; the limits are counted, never timed.
/// </para>
/// </summary>
public sealed class EGraph {

  private readonly List<int> _parent = [];
  private readonly Dictionary<string, int> _memo = new(StringComparer.Ordinal);
  private readonly SortedDictionary<int, List<ENode>> _classes = [];

  /// <summary>The work units spent so far.</summary>
  public long Work { get; set; }

  /// <summary>The distinct nodes of the graph.</summary>
  public int NodeCount => this._memo.Count;

  /// <summary>The classes of the graph.</summary>
  public int ClassCount => this._classes.Count;

  /// <summary>The rounds of the last <see cref="Run"/>.</summary>
  public int Iterations { get; private set; }

  /// <summary>The classes, by ascending id.</summary>
  public IEnumerable<int> Classes => this._classes.Keys;

  /// <summary>The class an id belongs to now.</summary>
  public int Find(int id) {
    while (this._parent[id] != id) {
      this._parent[id] = this._parent[this._parent[id]];
      id = this._parent[id];
    }

    return id;
  }

  /// <summary>Whether two ids are one class.</summary>
  public bool Same(int a, int b) => this.Find(a) == this.Find(b);

  /// <summary>The nodes of a class, in the order they came in.</summary>
  public IReadOnlyList<ENode> NodesOf(int cls) => this._classes[this.Find(cls)];

  /// <summary>The constant a class holds, or <see langword="null"/>.</summary>
  public ENode? ConstantOf(int cls) {
    foreach (var node in this.NodesOf(cls)) {
      ++this.Work;
      if (node.Kind == ENodeKind.Constant)
        return node;
    }

    return null;
  }

  private ENode Canonical(ENode node) => node.Kids.Count == 0 ? node : node.With([.. node.Kids.Select(this.Find)]);

  /// <summary>Adds a node, or finds the class that holds it.</summary>
  /// <returns>The class.</returns>
  public int Add(ENode node) {
    ArgumentNullException.ThrowIfNull(node);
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

  /// <summary>Adds a term: each of its nodes, its classes as they are.</summary>
  /// <returns>The class of the term.</returns>
  public int Add(ETerm term) {
    ArgumentNullException.ThrowIfNull(term);
    return term.Kind == ENodeKind.Class
      ? this.Find((int)term.Value)
      : this.Add(new ENode(term.Kind, term.Op, term.Type, term.Value, [.. term.Kids.Select(this.Add)]));
  }

  /// <summary>Merges two classes; the smaller id stays the root.</summary>
  /// <returns>Whether they were two classes.</returns>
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

  /// <summary>Restores the invariants: every node canonical and once in the memo, congruent classes one class.</summary>
  public void Rebuild() {
    bool merged;
    do {
      merged = false;
      this._memo.Clear();
      foreach (var cls in this._classes.Keys.ToList()) {
        if (!this._classes.TryGetValue(cls, out var members))
          continue;

        var nodes = new List<ENode>(members.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in members) {
          ++this.Work;
          var canonical = this.Canonical(node);
          if (seen.Add(canonical.Key))
            nodes.Add(canonical);
        }

        this._classes[cls] = nodes;
        foreach (var node in nodes) {
          if (this._memo.TryGetValue(node.Key, out var other) && this.Find(other) != this.Find(cls))
            merged |= this.Union(other, cls);
          else
            this._memo[node.Key] = this.Find(cls);
        }
      }
    } while (merged);
  }

  /// <summary>
  /// Applies the rewrites until a round adds nothing, or until a limit; the graph as it stands then holds
  /// only proven equalities, so extraction may run from it whatever the reason of the stop.
  /// </summary>
  /// <param name="rewrites">The rewrites, in the order they are offered each node.</param>
  /// <param name="budget">The most work units, counted from <see cref="Work"/> as it is.</param>
  /// <param name="nodeLimit">The most e-nodes.</param>
  /// <param name="iterationLimit">The most rounds.</param>
  /// <param name="applied">Is told each rewrite that added an equality.</param>
  /// <returns>Why the run stopped.</returns>
  public SaturationStop Run(IReadOnlyList<SaturationRewrite> rewrites, long budget, int nodeLimit, int iterationLimit, Action<SaturationRewrite>? applied = null) {
    ArgumentNullException.ThrowIfNull(rewrites);
    var limit = this.Work + budget;
    for (this.Iterations = 0; this.Iterations < iterationLimit; ++this.Iterations) {
      var matches = new List<(int Class, ETerm Term, SaturationRewrite Rewrite)>();
      foreach (var cls in this._classes.Keys.ToList())
        foreach (var node in this._classes[cls].ToList())
          foreach (var rewrite in rewrites) {
            foreach (var term in rewrite.Apply(this, cls, node))
              matches.Add((cls, term, rewrite));
            if (this.Work > limit)
              return SaturationStop.Budget;
          }

      var changed = false;
      foreach (var (cls, term, rewrite) in matches) {
        if (this.Union(cls, this.Add(term))) {
          changed = true;
          applied?.Invoke(rewrite);
        }

        if (this.NodeCount > nodeLimit) {
          this.Rebuild();
          return SaturationStop.NodeLimit;
        }
      }

      this.Rebuild();
      if (this.Work > limit)
        return SaturationStop.Budget;
      if (!changed)
        return SaturationStop.Saturated;
    }

    return SaturationStop.IterationLimit;
  }

}
