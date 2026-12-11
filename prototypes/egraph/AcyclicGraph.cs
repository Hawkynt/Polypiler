using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Prototypes.EGraph;

/// <summary>
/// Option 2: an acyclic e-graph after Cranelift's aegraph (bytecodealliance/wasmtime,
/// cranelift/codegen/src/egraph, Apache-2.0 WITH LLVM-exception, converted in outline). Every value is
/// a node or a union of two earlier values, so the graph has no cycles and needs no rebuilding. A node
/// is simplified once, when it is inserted: the rules see it and the alternatives its operands had at
/// that moment; each result is inserted in turn (to a rewrite depth of 5, Cranelift's
/// <c>REWRITE_LIMIT</c>) and joined to it by a union value. A later union never reaches the users that
/// were built before it, which is the equality the design gives up for its single pass.
/// </summary>
public sealed class AcyclicGraph : IGraph {
  public const int RewriteDepthLimit = 5;
  public const int MatchesPerNodeLimit = 5;

  private readonly List<ENode?> _nodes = [];
  private readonly List<(int A, int B)> _unions = [];
  private readonly Dictionary<string, int> _memo = new(StringComparer.Ordinal);
  private readonly IReadOnlyList<Rule> _rules;
  private readonly long _workBudget;

  public AcyclicGraph(IReadOnlyList<Rule> rules, long workBudget) {
    this._rules = rules;
    this._workBudget = workBudget;
  }

  public long Work { get; set; }
  public bool BudgetExhausted { get; private set; }
  public int ValueCount => this._nodes.Count;
  public int NodeCount => this._nodes.Count(n => n is not null);

  public bool Same(int a, int b) => a == b || this.Members(a).Contains(b) || this.Members(b).Contains(a);

  /// <summary>The values of a union tree, the value itself included.</summary>
  public IEnumerable<int> Members(int v) {
    var stack = new Stack<int>();
    stack.Push(v);
    while (stack.Count > 0) {
      var x = stack.Pop();
      yield return x;
      if (this._nodes[x] is null) {
        stack.Push(this._unions[x].B);
        stack.Push(this._unions[x].A);
      }
    }
  }

  public IEnumerable<ENode> NodesOf(int v) => this.Members(v).Select(m => this._nodes[m]).OfType<ENode>();

  public ENode? Node(int v) => this._nodes[v];
  public (int A, int B) UnionOf(int v) => this._unions[v];

  private int NewValue(ENode? node, (int, int) union) {
    this._nodes.Add(node);
    this._unions.Add(union);
    return this._nodes.Count - 1;
  }

  public int InsertTerm(Term t, int depth = 0) => t.Op == "@"
    ? (int)t.Value
    : this.Insert(new ENode(t.Op, t.Type, t.Value, [.. t.Kids.Select(k => this.InsertTerm(k, depth))]), depth);

  public int Insert(ENode node, int depth = 0) {
    ++this.Work;
    if (this._memo.TryGetValue(node.Key, out var known))
      return known;
    var v = this.NewValue(node, (-1, -1));
    this._memo[node.Key] = v;
    if (depth >= RewriteDepthLimit || node.IsLeaf)
      return v;
    var matches = 0;
    foreach (var rule in this._rules) {
      if (this.Work > this._workBudget) {
        this.BudgetExhausted = true;
        break;
      }
      foreach (var t in rule.Apply(this, node).ToList()) {
        var r = this.InsertTerm(t, depth + 1);
        if (!this.Same(v, r)) {
          ++this.Work;
          v = this.NewValue(null, (v, r));
        }
        if (++matches >= MatchesPerNodeLimit)
          break;
      }
      if (matches >= MatchesPerNodeLimit)
        break;
    }
    this._memo[node.Key] = v;
    return v;
  }
}
