using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Optimize.Saturation;

/// <summary>
/// A semantic recognizer of the rule table (O0100, O0102, O0125, …) as a rewrite of the e-graph (ADR
/// 0304, decision 3): offered a class, it sees the class as one expression - each operand class by the
/// node it came in with, to <see cref="Depth"/> levels, deeper ones as locals that stand for their class
/// - and proposes what the rule replaces it by, which the rule adds only once its prover proved it
/// equal, as in the greedy fixpoint. A recognizer is offered every form it has not seen once.
/// </summary>
public sealed class RecognizerRewrite : SaturationRewrite {

  /// <summary>The levels of a class shown to a recognizer.</summary>
  public const int Depth = 6;

  private readonly IrRule _rule;
  private readonly RuleContext _context;
  private readonly List<IrLocal> _leaves;
  private readonly Func<string> _position;
  private readonly HashSet<string> _offered = new(StringComparer.Ordinal);
  private readonly Dictionary<int, IrLocal> _standIns = [];

  /// <summary>Makes the rewrite of a rule over the leaves of a region.</summary>
  public RecognizerRewrite(IrRule rule, RuleContext context, List<IrLocal> leaves, Func<string> position)
    : base(rule?.Id ?? throw new ArgumentNullException(nameof(rule)), rule.Name, "recognizer") {
    this._rule = rule;
    this._context = context ?? throw new ArgumentNullException(nameof(context));
    this._leaves = leaves ?? throw new ArgumentNullException(nameof(leaves));
    this._position = position ?? throw new ArgumentNullException(nameof(position));
  }

  /// <summary>The proofs of the candidates the rule added, as the rule reported them.</summary>
  public List<string> Proofs { get; } = [];

  /// <inheritdoc/>
  public override IEnumerable<ETerm> Apply(EGraph graph, int cls, ENode node) {
    ArgumentNullException.ThrowIfNull(graph);
    ArgumentNullException.ThrowIfNull(node);
    if (node.IsLeaf || !ReferenceEquals(graph.NodesOf(cls)[0], node))
      yield break;

    var classes = new Dictionary<IrLocal, int>(ReferenceEqualityComparer.Instance);
    var shown = this.Shown(graph, node, Depth, classes);
    var key = shown.ToString();
    if (!this._offered.Add(key))
      yield break;

    graph.Work += IrTreeSize(shown);
    IrExpr? replacement = null;
    try {
      this._context.BeginAttempt(this._position, this._rule.Id);
      if (!this._rule.TryApply(shown, this._context, out replacement) || replacement.Type != shown.Type)
        replacement = null;
    } catch (Exception exception) when (exception is not RecognitionStopException) {
      replacement = null;
    }

    if (replacement is null || SaturationTerms.Term(replacement, this._leaves, classes) is not { } term)
      yield break;

    var (proof, _) = this._context.ReportApplication();
    this.Proofs.Add(proof ?? "unproven");
    yield return term;
  }

  private static int IrTreeSize(IrExpr expression) => 1 + IrTree.Operands(expression).Sum(IrTreeSize);

  /// <summary>A node as an expression: each operand class by its first node, to a depth; deeper, a local that stands for the class.</summary>
  private IrExpr Shown(EGraph graph, ENode node, int depth, Dictionary<IrLocal, int> classes) {
    if (node.IsLeaf)
      return SaturationTerms.Leaf(node, this._leaves);

    var operands = new List<IrExpr>(node.Kids.Count);
    foreach (var kid in node.Kids) {
      var first = graph.NodesOf(kid)[0];
      if (first.IsLeaf || depth > 1) {
        operands.Add(this.Shown(graph, first, depth - 1, classes));
        continue;
      }

      var root = graph.Find(kid);
      if (!this._standIns.TryGetValue(root, out var standIn))
        this._standIns[root] = standIn = new IrLocal($"class{root}", first.Type);
      classes[standIn] = root;
      operands.Add(new IrLocalRef(standIn));
    }

    return SaturationTerms.Expression(node, operands);
  }

}
