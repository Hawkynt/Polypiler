using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Core;
using Polypiler.Core.Verification.Capabilities;
using Polypiler.Core.Verification.Gates;
using Polypiler.Core.Verification.Manifests;

namespace Polypiler.Tooling.Report;

/// <summary>
/// Folds the gate records of every CI leg of one commit into the compatibility dashboard (#637, PRD §8
/// P4, §23.6). A leg is a folder of the run tree holding <c>run.json</c> (<see cref="RunDescription"/>)
/// and <c>gates/</c>, whose records <see cref="GateStore"/> checks against their evidence below the leg's
/// folder. The pairs are those of the capability report and those with a record in any leg; a cell is
/// the state <see cref="GateStore.StateOf"/> gives the leg's record, <see cref="StatePalette.NotRun"/>
/// without one; a pair's summary is the lowest state among the legs that ran it, <c>planned</c> when
/// none did. Nothing can set, raise or hide a state: evidence of another commit, a missing description
/// and a record the store rejects refuse the whole dashboard.
/// </summary>
public static class DashboardAggregator {

  /// <summary>The folder of a leg's gate records.</summary>
  public const string GatesFolder = "gates";

  /// <summary><c>PLY0090</c>: the evidence of a leg is missing or of another commit.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Stale = new("PLY0090", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "dashboard evidence missing or stale: {0}", "dashboard.evidence");

  /// <summary>Aggregates a run tree.</summary>
  /// <param name="runs">The run tree: one folder per leg.</param>
  /// <param name="shown">The run tree as the command line named it, for the diagnostics.</param>
  /// <param name="commit">The commit every leg must have run.</param>
  /// <param name="capabilities">The capability report whose pairs are listed even where no leg ran them.</param>
  /// <param name="sink">Receives <c>PLY0090</c> and the <c>PLY0058</c> of a rejected gate record.</param>
  /// <returns>The dashboard, or <see langword="null"/> when the sink received anything.</returns>
  public static DashboardModel? Aggregate(string runs, string shown, string commit, CapabilityReport capabilities, IDiagnosticSink sink) {
    ArgumentNullException.ThrowIfNull(runs);
    ArgumentNullException.ThrowIfNull(shown);
    ArgumentNullException.ThrowIfNull(commit);
    ArgumentNullException.ThrowIfNull(capabilities);
    ArgumentNullException.ThrowIfNull(sink);
    var problems = new DiagnosticBag();
    var folders = Directory.GetDirectories(runs).Order(StringComparer.Ordinal).ToList();
    if (folders.Count == 0)
      problems.Report(Diagnostic.Create(Stale, null, $"no CI leg found in '{shown}'"));

    var legs = new List<(RunDescription Run, GateStore Store, string Root)>();
    foreach (var folder in folders) {
      var name = Path.GetFileName(folder);
      var described = Path.Combine(folder, RunDescription.FileName);
      if (!File.Exists(described)) {
        problems.Report(Diagnostic.Create(Stale, null, $"leg '{name}' has no {RunDescription.FileName}"));
        continue;
      }

      var run = RunDescription.Parse(File.ReadAllText(described), out var errors);
      if (run is null) {
        foreach (var error in errors)
          problems.Report(Diagnostic.Create(Stale, null, $"leg '{name}': {RunDescription.FileName} {error}"));
        continue;
      }

      if (run.Commit != commit)
        problems.Report(Diagnostic.Create(Stale, null, $"leg '{run.Leg}' ran commit {run.Commit}"));
      if (legs.Any(other => other.Run.Leg == run.Leg))
        problems.Report(Diagnostic.Create(Stale, null, $"two legs are named '{run.Leg}'"));

      var store = GateStore.Load(Path.Combine(folder, GatesFolder), problems);
      foreach (var pair in store.Pairs.Where(pair => store.CommitOf(pair) != run.Commit))
        problems.Report(Diagnostic.Create(Stale, null, $"gate record '{name}/{GatesFolder}/{pair.FileName}' names commit {store.CommitOf(pair)}, but leg '{run.Leg}' ran {run.Commit}"));

      legs.Add((run, store, folder));
    }

    foreach (var problem in problems.Items)
      sink.Report(problem);
    if (problems.Items.Count > 0)
      return null;

    legs.Sort((left, right) => StringComparer.Ordinal.Compare(left.Run.Leg, right.Run.Leg));
    var keys = capabilities.Pairs.Select(pair => (pair.From, pair.To, pair.SourceProfile, pair.TargetProfile))
      .Concat(legs.SelectMany(leg => leg.Store.Pairs.Select(pair => (pair.From, pair.To, pair.SourceProfile, pair.TargetProfile))))
      .Distinct()
      .OrderBy(key => key.From, StringComparer.Ordinal).ThenBy(key => key.To, StringComparer.Ordinal)
      .ThenBy(key => key.SourceProfile, StringComparer.Ordinal).ThenBy(key => key.TargetProfile, StringComparer.Ordinal)
      .ToList();

    var pairs = new List<DashboardPair>();
    foreach (var (from, to, sourceProfile, targetProfile) in keys) {
      var key = PairKey.IsPart(from) && PairKey.IsPart(to) && PairKey.IsPart(sourceProfile) && PairKey.IsPart(targetProfile) ? new PairKey(from, to, sourceProfile, targetProfile) : null;
      var cells = legs.Select(leg => KeyValuePair.Create(leg.Run.Leg, Cell(leg.Run, leg.Store, leg.Root, key))).ToList();
      var ran = cells.Where(cell => cell.Value.State != StatePalette.NotRun).Select(cell => Parsed(cell.Value.State)).ToList();
      pairs.Add(new(from, to, sourceProfile, targetProfile, GateStates.Name(ran.Count == 0 ? GateState.Planned : ran.Min()), cells));
    }

    return new(commit, [.. legs.Select(leg => leg.Run)], pairs);
  }

  private static DashboardCell Cell(RunDescription run, GateStore store, string root, PairKey? key) {
    if (key is null || !store.Pairs.Contains(key))
      return new(StatePalette.NotRun, 0, run.RunUrl, []);

    var fixtures = store.FixturesOf(key);
    var toolchains = fixtures.SelectMany(fixture => fixture.Evidence)
      .Where(evidence => evidence.Kind == GateStates.Manifest)
      .SelectMany(evidence => ManifestReader.Read(Path.Combine(root, evidence.Path), new DiagnosticBag())!.Toolchains)
      .Select(toolchain => KeyValuePair.Create(toolchain.Key, toolchain.Version))
      .Distinct()
      .OrderBy(toolchain => toolchain.Key, StringComparer.Ordinal).ThenBy(toolchain => toolchain.Value, StringComparer.Ordinal)
      .ToList();
    return new(GateStates.Name(store.StateOf(key)), fixtures.Count, run.RunUrl, toolchains);
  }

  private static GateState Parsed(string name) {
    GateStates.TryParse(name, out var state);
    return state;
  }

}
