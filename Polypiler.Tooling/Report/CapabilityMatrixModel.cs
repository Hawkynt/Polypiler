using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Core.Verification.Gates;

namespace Polypiler.Tooling.Report;

/// <summary>
/// One cell of the capability matrix: a source language translated to a target language, at the
/// highest state among the profile pairs of the report for that combination.
/// </summary>
/// <param name="From">The source language.</param>
/// <param name="To">The target language.</param>
/// <param name="State">The highest state of the profile pairs; <see cref="GateState.Planned"/> when there is none or none has evidence.</param>
/// <param name="Differing">Whether the profile pairs are not all at the same state.</param>
/// <param name="Evidenced">Whether at least one profile pair has evidence, so that the cell has a detail section of its own.</param>
public sealed record CapabilityMatrixCell(string From, string To, GateState State, bool Differing, bool Evidenced) {

  /// <summary>The text the cell shows: the state's name, followed by <c>*</c> when the profile pairs differ.</summary>
  public string Text => GateStates.Name(this.State) + (this.Differing ? "*" : "");

  /// <summary>The fragment the cell links to: its detail section, or the shared section of planned pairs.</summary>
  public string Anchor => this.Evidenced ? CapabilityMatrixModel.AnchorOf(this.From, this.To) : CapabilityMatrixModel.PlannedAnchor;

}

/// <summary>
/// The capability report of PRD §23.6 as a grid of source languages against target languages (#182):
/// the languages of the report, the cell of every combination, the profile pairs behind each cell with
/// evidence and the number of cells per state. Built from the report alone; it raises, merges across
/// combinations or hides no state.
/// </summary>
public sealed class CapabilityMatrixModel {

  /// <summary>The id of the section every cell without evidence links to.</summary>
  public const string PlannedAnchor = "pair.planned";

  private readonly Dictionary<(string, string), CapabilityMatrixCell> _cells;

  private readonly Dictionary<(string, string), IReadOnlyList<CapabilityPair>> _details;

  private CapabilityMatrixModel(string commit, IReadOnlyList<string> languages, Dictionary<(string, string), CapabilityMatrixCell> cells, Dictionary<(string, string), IReadOnlyList<CapabilityPair>> details) {
    this.Commit = commit;
    this.Languages = languages;
    this._cells = cells;
    this._details = details;
    this.Cells = [.. languages.SelectMany(from => languages.Select(to => cells[(from, to)]))];
    var counts = this.Cells.GroupBy(cell => cell.State).ToDictionary(group => group.Key, group => group.Count());
    this.Legend = [.. Enum.GetValues<GateState>().Select(state => (state, counts.GetValueOrDefault(state)))];
  }

  /// <summary>The commit the report was generated at.</summary>
  public string Commit { get; }

  /// <summary>
  /// The languages of the report, rows and columns alike: every source and target language its pairs
  /// name, in the ordinal order the report sorts its pairs by.
  /// </summary>
  public IReadOnlyList<string> Languages { get; }

  /// <summary>Every cell, row by row: <see cref="Languages"/> squared, the diagonal included.</summary>
  public IReadOnlyList<CapabilityMatrixCell> Cells { get; }

  /// <summary>The eleven values, <see cref="GateState.Planned"/> first and the states of PRD §23.6 in order, each with the number of cells that show it.</summary>
  public IReadOnlyList<(GateState State, int Cells)> Legend { get; }

  /// <summary>The combinations with a detail section, in the order of the grid.</summary>
  public IEnumerable<CapabilityMatrixCell> Evidenced => this.Cells.Where(cell => cell.Evidenced);

  /// <summary>Whether any cell links to the shared section of planned pairs.</summary>
  public bool HasPlanned => this.Cells.Any(cell => !cell.Evidenced);

  /// <summary>The id of the detail section of a combination: <c>pair.&lt;from&gt;.&lt;to&gt;</c>.</summary>
  /// <param name="from">The source language.</param>
  /// <param name="to">The target language.</param>
  /// <returns>The id.</returns>
  public static string AnchorOf(string from, string to) => $"pair.{from}.{to}";

  /// <summary>The cell of a combination.</summary>
  /// <param name="from">The source language.</param>
  /// <param name="to">The target language.</param>
  /// <returns>The cell.</returns>
  /// <exception cref="KeyNotFoundException">A language is not one of <see cref="Languages"/>.</exception>
  public CapabilityMatrixCell Cell(string from, string to) => this._cells[(from, to)];

  /// <summary>The profile pairs of a combination, in the order of the report.</summary>
  /// <param name="from">The source language.</param>
  /// <param name="to">The target language.</param>
  /// <returns>The pairs; empty when the report has none.</returns>
  public IReadOnlyList<CapabilityPair> Details(string from, string to) => this._details.GetValueOrDefault((from, to)) ?? [];

  /// <summary>Builds the grid of a report.</summary>
  /// <param name="report">The capability report.</param>
  /// <returns>The model.</returns>
  public static CapabilityMatrixModel Build(CapabilityReport report) {
    ArgumentNullException.ThrowIfNull(report);
    var languages = report.Pairs.SelectMany(pair => new[] { pair.From, pair.To }).Distinct().Order(StringComparer.Ordinal).ToList();
    var details = report.Pairs.GroupBy(pair => (pair.From, pair.To)).ToDictionary(group => group.Key, group => (IReadOnlyList<CapabilityPair>)[.. group]);
    var cells = new Dictionary<(string, string), CapabilityMatrixCell>();
    foreach (var from in languages)
      foreach (var to in languages) {
        var pairs = details.GetValueOrDefault((from, to)) ?? [];
        var states = pairs.Select(pair => pair.State).ToList();
        cells[(from, to)] = new(from, to, states.DefaultIfEmpty(GateState.Planned).Max(), states.Distinct().Count() > 1, states.Any(state => state != GateState.Planned));
      }

    return new(report.Commit, languages, cells, details);
  }

}
