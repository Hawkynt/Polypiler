using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Cost;

namespace Polypiler.Core.Optimize.Saturation;

/// <summary>
/// The price of a node under a cost profile and an objective: the score of its operation's cost, the
/// constants and leaves free. Every operation also counts one unit below the score's scale, so that of
/// two forms that score the same the one with fewer operations is cheaper, and a node always costs more
/// than each of its operands - the cheapest choice of every class then forms no cycle.
/// </summary>
public sealed class ENodePricing(ICostModel costs, Objective objective) {

  /// <summary>The scale of a score against the unit an operation adds.</summary>
  public const long Scale = 1024;

  /// <summary>The price of a node alone, without its operands.</summary>
  public long Of(ENode node) {
    ArgumentNullException.ThrowIfNull(node);
    return node.IsLeaf ? 0 : (costs.Of(new OperationKey(node.OperatorName, node.Type.Kind.ToString().ToLowerInvariant())).Score(objective) * Scale) + 1;
  }

  /// <summary>The price of an expression of a region as a tree: the sum of the prices of its operations.</summary>
  public long Of(IrExpr expression) {
    ArgumentNullException.ThrowIfNull(expression);
    var leaves = new List<IrLocal>();
    return SaturationTerms.Term(expression, leaves) is { } term ? this.Of(term) : long.MaxValue;
  }

  private long Of(ETerm term)
    => term.Kind is ENodeKind.Constant or ENodeKind.Leaf or ENodeKind.Class
      ? 0
      : this.Of(new ENode(term.Kind, term.Op, term.Type, term.Value, [])) + term.Kids.Sum(this.Of);

}

/// <summary>Bottom-up extraction (egg's <c>Extractor</c>): the cheapest tree of every class, by fixpoint; of two nodes that cost the same, the one with the smaller key.</summary>
public sealed class EExtraction {

  private readonly EGraph _graph;
  private readonly Dictionary<int, (long Cost, ENode Node)> _best = [];

  /// <summary>Extracts from a graph as it stands.</summary>
  public EExtraction(EGraph graph, ENodePricing pricing) {
    ArgumentNullException.ThrowIfNull(graph);
    ArgumentNullException.ThrowIfNull(pricing);
    this._graph = graph;
    bool changed;
    do {
      changed = false;
      foreach (var cls in graph.Classes)
        foreach (var node in graph.NodesOf(cls)) {
          var total = pricing.Of(node);
          var known = true;
          foreach (var kid in node.Kids) {
            if (!this._best.TryGetValue(graph.Find(kid), out var operand)) {
              known = false;
              break;
            }

            total = Math.Min(long.MaxValue / 4, total + operand.Cost);
          }

          if (!known)
            continue;
          if (!this._best.TryGetValue(cls, out var current) || total < current.Cost
            || (total == current.Cost && string.CompareOrdinal(node.Key, current.Node.Key) < 0)) {
            this._best[cls] = (total, node);
            changed = true;
          }
        }
    } while (changed);
  }

  /// <summary>The cost of the cheapest tree of a class.</summary>
  public long Cost(int cls) => this._best[this._graph.Find(cls)].Cost;

  /// <summary>The cheapest tree of a class as IR over the leaves of its region.</summary>
  public IrExpr Expression(int cls, IReadOnlyList<IrLocal> leaves) {
    var node = this._best[this._graph.Find(cls)].Node;
    return node.IsLeaf
      ? SaturationTerms.Leaf(node, leaves)
      : SaturationTerms.Expression(node, [.. node.Kids.Select(kid => this.Expression(kid, leaves))]);
  }

}
