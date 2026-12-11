using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Cost;

namespace Polypiler.Prototypes.EGraph;

/// <summary>The price of one node under a cost profile and the Balanced objective (latency 4, size 1); leaves are free.</summary>
public sealed class Pricing(ICostModel model) {
  public long Of(ENode n) {
    if (n.IsLeaf)
      return 0;
    var cost = model.Of(new OperationKey(n.Op == "Conv" ? "Conv" : n.Op, n.Type.Kind.ToString().ToLowerInvariant()));
    return 4 * cost.Latency + cost.Size;
  }
}

/// <summary>The result of an extraction: the chosen term per root and the cost of the shared selection.</summary>
public sealed record Extracted(IReadOnlyList<Term> Roots, long DagCost, int DagNodes);

public static class Extract {

  /// <summary>egg's bottom-up extractor: the cheapest tree per class by fixpoint, then the distinct chosen nodes from the roots.</summary>
  public static Extracted FromEgg(EggGraph g, IReadOnlyList<int> roots, Pricing price) {
    var best = new Dictionary<int, (long Cost, ENode Node)>();
    bool changed;
    do {
      changed = false;
      foreach (var cls in g.Classes) {
        foreach (var n in g.NodesOf(cls)) {
          long total = price.Of(n);
          var ok = true;
          foreach (var k in n.Kids) {
            if (!best.TryGetValue(g.Find(k), out var kb)) {
              ok = false;
              break;
            }
            total = Math.Min(long.MaxValue / 4, total + kb.Cost);
          }
          if (ok && (!best.TryGetValue(cls, out var cur) || total < cur.Cost)) {
            best[cls] = (total, n);
            changed = true;
          }
        }
      }
    } while (changed);

    var chosen = new SortedDictionary<int, ENode>();
    Term Build(int cls) {
      var c = g.Find(cls);
      var n = best[c].Node;
      chosen[c] = n;
      return new Term(n.Op, n.Type, n.Value, [.. n.Kids.Select(Build)]);
    }
    var terms = roots.Select(Build).ToList();
    return new Extracted(terms, chosen.Values.Sum(price.Of), chosen.Values.Count(n => !n.IsLeaf));
  }

  /// <summary>The aegraph's extractor: one pass in value order, since every operand and union member is older than its user.</summary>
  public static Extracted FromAcyclic(AcyclicGraph g, IReadOnlyList<int> roots, Pricing price) {
    var cost = new long[g.ValueCount];
    var pick = new int[g.ValueCount];
    for (var v = 0; v < g.ValueCount; ++v) {
      if (g.Node(v) is { } n) {
        long total = price.Of(n);
        foreach (var k in n.Kids)
          total = Math.Min(long.MaxValue / 4, total + cost[k]);
        cost[v] = total;
        pick[v] = v;
      } else {
        var (a, b) = g.UnionOf(v);
        (cost[v], pick[v]) = cost[b] < cost[a] ? (cost[b], pick[b]) : (cost[a], pick[a]);
      }
    }

    var chosen = new SortedDictionary<int, ENode>();
    Term Build(int v) {
      var at = pick[v];
      var n = g.Node(at)!;
      chosen[at] = n;
      return new Term(n.Op, n.Type, n.Value, [.. n.Kids.Select(Build)]);
    }
    var terms = roots.Select(Build).ToList();
    return new Extracted(terms, chosen.Values.Sum(price.Of), chosen.Values.Count(n => !n.IsLeaf));
  }
}
