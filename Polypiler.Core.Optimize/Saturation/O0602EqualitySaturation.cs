using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Optimize.Saturation;

/// <summary>A region O0602 changed: where, the proof of its rewrites, and why its saturation stopped.</summary>
/// <param name="Position">The statement, as the path of 1-based statement positions <see cref="RuleApplication"/> uses.</param>
/// <param name="Proof">The proof classes of the rewrites applied, joined; extraction adds none.</param>
/// <param name="Stop">Why the saturation of the region stopped.</param>
/// <param name="Before">The cost of the region as it was.</param>
/// <param name="After">The cost of the form extracted.</param>
public sealed record SaturatedRegion(string Position, string Proof, SaturationStop Stop, long Before, long After) {

  /// <summary>The detail of the remark: <c>saturated</c>, or <c>budget</c> for a region stopped at a limit.</summary>
  public string Detail => this.Stop == SaturationStop.Saturated ? "saturated" : "budget";

}

/// <summary>What O0602 made of a function.</summary>
/// <param name="Function">The function.</param>
/// <param name="Regions">The regions it replaced, in the order of the statements.</param>
/// <param name="Stopped">The regions whose saturation stopped at a limit, replaced or not.</param>
/// <param name="Work">The work units spent.</param>
public sealed record SaturationResult(IrFunction Function, IReadOnlyList<SaturatedRegion> Regions, int Stopped, long Work);

/// <summary>
/// O0602, equality saturation (ADR 0304, #2229): every maximal pure expression region of a function
/// (<see cref="SaturationTerms"/>) becomes an e-graph, which the identities of
/// <see cref="SaturationRewrites.Identities"/> and the semantic recognizers of the rule table
/// (<see cref="RecognizerRewrite"/>) grow until a round adds nothing or a limit is reached; the cheapest
/// form under the profile's cost model and objective replaces the region where it is cheaper than the
/// region. The region is in its own graph, so extraction never chooses a dearer form. The replacement
/// keeps the region as the original part of an <see cref="IrAlternative"/>, as every rewrite of the
/// optimizer does (ADR 0400). It runs after the rule fixpoint, so the greedy result is the region it
/// starts from.
/// </summary>
public static class O0602EqualitySaturation {

  /// <summary>The optimization number.</summary>
  public const string Id = "O0602";

  /// <summary>What the optimization does.</summary>
  public const string Name = "equality saturation";

  /// <summary>The most e-nodes of a region's graph.</summary>
  public const int NodeLimit = 10_000;

  /// <summary>The most rounds of a region's saturation.</summary>
  public const int IterationLimit = 30;

  /// <summary>Saturates and extracts the regions of a function.</summary>
  /// <param name="function">The function.</param>
  /// <param name="costs">The cost model of the profile.</param>
  /// <param name="objective">What extraction minimizes.</param>
  /// <param name="budget">The work units of the function, shared by its regions in the order of its statements.</param>
  /// <param name="recognizers">The recognizers offered as rewrites, with the context they run in; none for identities alone.</param>
  /// <returns>The function and its regions.</returns>
  public static SaturationResult Run(IrFunction function, ICostModel costs, Objective objective, long budget, IReadOnlyList<IrRule>? recognizers = null, Func<RuleContext>? context = null) {
    ArgumentNullException.ThrowIfNull(function);
    ArgumentNullException.ThrowIfNull(costs);
    var run = new Saturating(costs, objective, budget, recognizers ?? [], context);
    var body = run.Block(function.Body, "");
    return new(function with { Body = body }, run.Regions, run.Stopped, run.Work);
  }

  private sealed class Saturating(ICostModel costs, Objective objective, long budget, IReadOnlyList<IrRule> recognizers, Func<RuleContext>? context) {

    private readonly ENodePricing _pricing = new(costs, objective);
    private readonly IReadOnlyList<SaturationRewrite> _identities = SaturationRewrites.Identities();
    private RuleContext? _context;
    private string _position = "";

    public List<SaturatedRegion> Regions { get; } = [];

    public int Stopped { get; private set; }

    public long Work { get; private set; }

    public IrBlock Block(IrBlock block, string path) {
      var statements = new List<IrStmt>(block.Statements.Count);
      for (var index = 0; index < block.Statements.Count; ++index)
        statements.Add(this.Statement(block.Statements[index], path.Length == 0 ? (index + 1).ToString(CultureInfo.InvariantCulture) : $"{path}.{index + 1}"));
      return block with { Statements = statements };
    }

    private IrStmt Statement(IrStmt statement, string position) {
      switch (statement) {
        case IrBlock block:
          return this.Block(block, position);
        case IrAlternativeStmt alternative:
          // Only the chosen part is optimized further; the original stays as it was.
          return alternative with { Chosen = this.Block(alternative.Chosen, position) };
      }

      this._position = position;
      var expressions = IrTree.Expressions(statement).Select(expression => this.Expression(expression, false)).ToList();
      var nested = 0;
      var blocks = IrTree.Blocks(statement).Select(inner => this.Block(inner, $"{position}.{++nested}")).ToList();
      return IrTree.With(statement, expressions, blocks);
    }

    /// <summary>An expression with each maximal region in it replaced by its cheapest form.</summary>
    private IrExpr Expression(IrExpr expression, bool chosen) {
      switch (expression) {
        case IrAlternative alternative:
          return alternative with { Chosen = this.Expression(alternative.Chosen, true) };
        case IrLambda:
          // A lambda's body is a function of its own; its statements are not positions of this one.
          return expression;
      }

      if (SaturationTerms.InRegion(expression) && this.Region(expression) is { } replacement)
        return chosen ? replacement : new IrAlternative(replacement, IrAlternatives.Original(expression));

      var operands = IrTree.Operands(expression);
      return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(operand => this.Expression(operand, false))]);
    }

    /// <summary>The cheapest form of a region where it is cheaper than the region; <see langword="null"/> otherwise.</summary>
    private IrExpr? Region(IrExpr region) {
      var leaves = new List<IrLocal>();
      var graph = new EGraph();
      var root = graph.Add(SaturationTerms.Term(region, leaves)!);
      var rewrites = this._identities.ToList();
      var recognizing = new List<RecognizerRewrite>();
      if (recognizers.Count > 0 && context is not null) {
        this._context ??= context();
        var position = this._position;
        foreach (var rule in recognizers) {
          var rewrite = new RecognizerRewrite(rule, this._context, leaves, () => position);
          recognizing.Add(rewrite);
          rewrites.Add(rewrite);
        }
      }

      var proofs = new SortedSet<string>(StringComparer.Ordinal);
      var left = Math.Max(0, budget - this.Work);
      var stop = graph.Run(rewrites, left, NodeLimit, IterationLimit, rewrite => {
        if (rewrite is not RecognizerRewrite)
          proofs.Add(rewrite.ProofClass);
      });
      this.Work += graph.Work;
      if (stop != SaturationStop.Saturated)
        ++this.Stopped;

      var extraction = new EExtraction(graph, this._pricing);
      var before = this._pricing.Of(region);
      var after = extraction.Cost(root);
      if (after >= before)
        return null;

      foreach (var proof in recognizing.SelectMany(rewrite => rewrite.Proofs))
        proofs.Add(proof);
      var replacement = extraction.Expression(root, leaves);
      this.Regions.Add(new(this._position, string.Join(", ", proofs), stop, before, after));
      return replacement;
    }

  }

}
