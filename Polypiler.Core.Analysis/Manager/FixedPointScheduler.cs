using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Manager;

/// <summary>
/// How much work the fixed-point iteration of analyses may do. Budgets count work - sweeps and rounds -
/// never time, so that a result is the same on every machine.
/// </summary>
/// <param name="MaxSweepsPerAnalysis">The most sweeps over the blocks one analysis may take, at least 1.</param>
/// <param name="MaxRoundsAcrossAnalyses">The most rounds over mutually dependent analyses, at least 1.</param>
/// <param name="WidenAfter">The sweeps after which each new fact is widened against the previous one; <see cref="int.MaxValue"/> never widens.</param>
public sealed record AnalysisBudget(int MaxSweepsPerAnalysis = 16, int MaxRoundsAcrossAnalyses = 4, int WidenAfter = 3) {

  /// <summary>The budget of every analysis unless a caller asks for another.</summary>
  public static AnalysisBudget Default { get; } = new();

  /// <summary>Throws when a limit is out of range.</summary>
  /// <exception cref="ArgumentOutOfRangeException">A sweep or round limit is below 1, or <see cref="WidenAfter"/> is negative.</exception>
  public void Validate() {
    ArgumentOutOfRangeException.ThrowIfLessThan(this.MaxSweepsPerAnalysis, 1, nameof(this.MaxSweepsPerAnalysis));
    ArgumentOutOfRangeException.ThrowIfLessThan(this.MaxRoundsAcrossAnalyses, 1, nameof(this.MaxRoundsAcrossAnalyses));
    ArgumentOutOfRangeException.ThrowIfNegative(this.WidenAfter, nameof(this.WidenAfter));
  }

}

/// <summary>The fact of a block computed from the facts the other blocks have so far.</summary>
/// <typeparam name="TFact">The fact type.</typeparam>
/// <param name="block">The block.</param>
/// <param name="factOf">The current fact of any block of the function; the domain's Unreachable before its first visit.</param>
/// <returns>The block's new fact.</returns>
public delegate TFact BlockTransfer<TFact>(IrBlock block, Func<IrBlock, TFact> factOf);

/// <summary>An analysis that refines its facts from those of the analyses it cooperates with, one round at a time.</summary>
public interface ICooperatingAnalysis {

  /// <summary>The name of the analysis, which orders the analyses of a round and which PLY0301 quotes.</summary>
  string Name { get; }

  /// <summary>Refines the analysis's facts from the current facts of the others.</summary>
  /// <returns>Whether any fact changed.</returns>
  bool Refine();

  /// <summary>Replaces every fact of the analysis by its domain's Unknown: the rounds ran out before a fixed point.</summary>
  void GiveUp();

}

/// <summary>
/// Iterates analyses to a fixed point under an <see cref="AnalysisBudget"/>, deterministically: the blocks
/// of a function are swept in the order of <see cref="FunctionLayout.Blocks"/> - the body first, each block
/// before the blocks it holds, siblings in the order they appear - which on the structured IR is a reverse
/// postorder of the blocks, ties broken by the block's number; mutually dependent analyses run in the order
/// of their names. When a budget runs out, the affected facts become Unknown - never the last intermediate
/// state - and <c>PLY0301</c> is recorded once per function and analysis.
/// </summary>
public sealed class FixedPointScheduler {

  private readonly List<Diagnostic> _diagnostics = [];
  private readonly HashSet<(string Function, string Analysis)> _exhausted = [];

  /// <summary>Creates a scheduler.</summary>
  /// <param name="budget">The budget.</param>
  /// <exception cref="ArgumentOutOfRangeException">A limit of the budget is out of range.</exception>
  public FixedPointScheduler(AnalysisBudget budget) {
    ArgumentNullException.ThrowIfNull(budget);
    budget.Validate();
    this.Budget = budget;
  }

  /// <summary>The budget.</summary>
  public AnalysisBudget Budget { get; }

  /// <summary>PLY0301, once per function and analysis that ran out of its budget, in the order they did.</summary>
  public IReadOnlyList<Diagnostic> Diagnostics => this._diagnostics;

  /// <summary>
  /// The facts of the blocks of a function at the fixed point of a transfer: sweeps over the blocks until
  /// one changes nothing, widening each new fact after <see cref="AnalysisBudget.WidenAfter"/> sweeps.
  /// </summary>
  /// <typeparam name="TFact">The fact type.</typeparam>
  /// <param name="analysis">The name of the analysis, for PLY0301.</param>
  /// <param name="function">The function.</param>
  /// <param name="domain">The domain of the facts.</param>
  /// <param name="transfer">The fact of a block from the current facts.</param>
  /// <returns>The fact of every block, in sweep order; every one Unknown when the sweeps ran out.</returns>
  public IReadOnlyList<KeyValuePair<IrBlock, TFact>> Solve<TFact>(string analysis, IrFunction function, IFactDomain<TFact> domain, BlockTransfer<TFact> transfer) {
    ArgumentException.ThrowIfNullOrWhiteSpace(analysis);
    ArgumentNullException.ThrowIfNull(function);
    ArgumentNullException.ThrowIfNull(domain);
    ArgumentNullException.ThrowIfNull(transfer);
    var blocks = new FunctionLayout(function).Blocks;
    var facts = new Dictionary<IrBlock, TFact>(ReferenceEqualityComparer.Instance);
    TFact FactOf(IrBlock block) => facts.TryGetValue(block, out var fact) ? fact : domain.Unreachable;

    for (var sweep = 1; sweep <= this.Budget.MaxSweepsPerAnalysis; ++sweep) {
      var changed = false;
      foreach (var block in blocks) {
        var previous = FactOf(block);
        var next = transfer(block, FactOf);
        if (sweep > this.Budget.WidenAfter)
          next = domain.Widen(previous, next);

        if (EqualityComparer<TFact>.Default.Equals(previous, next))
          continue;

        facts[block] = next;
        changed = true;
      }

      if (!changed)
        return [.. blocks.Select(block => KeyValuePair.Create(block, FactOf(block)))];
    }

    this.Exhausted(function.Name, analysis);
    return [.. blocks.Select(block => KeyValuePair.Create(block, domain.Unknown))];
  }

  /// <summary>
  /// Runs analyses that refine each other, in the order of their names, round after round until a round
  /// changes nothing; when <see cref="AnalysisBudget.MaxRoundsAcrossAnalyses"/> rounds were not enough,
  /// every one of them gives up.
  /// </summary>
  /// <param name="function">The name of the function analysed, for PLY0301.</param>
  /// <param name="analyses">The analyses, in any order.</param>
  /// <returns>The rounds taken; the budget plus one when the analyses gave up.</returns>
  /// <exception cref="ArgumentException">Two analyses share a name.</exception>
  public int SolveTogether(string function, IEnumerable<ICooperatingAnalysis> analyses) {
    ArgumentNullException.ThrowIfNull(function);
    ArgumentNullException.ThrowIfNull(analyses);
    var ordered = analyses.OrderBy(analysis => analysis.Name, StringComparer.Ordinal).ToList();
    if (ordered.Select(analysis => analysis.Name).Distinct(StringComparer.Ordinal).Count() != ordered.Count)
      throw new ArgumentException("Two cooperating analyses share a name.", nameof(analyses));

    for (var round = 1; round <= this.Budget.MaxRoundsAcrossAnalyses; ++round) {
      var changed = false;
      foreach (var analysis in ordered)
        changed |= analysis.Refine();

      if (!changed)
        return round;
    }

    foreach (var analysis in ordered) {
      analysis.GiveUp();
      this.Exhausted(function, analysis.Name);
    }

    return this.Budget.MaxRoundsAcrossAnalyses + 1;
  }

  private void Exhausted(string function, string analysis) {
    if (this._exhausted.Add((function, analysis)))
      this._diagnostics.Add(Diagnostic.Create(AnalysisDiagnostics.Budget, null, analysis, function));
  }

}
