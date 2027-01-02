using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Optimize.Specialize;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Optimize;

/// <summary>The stages of the optimizer, in the order <c>translate</c> runs them (#157).</summary>
public enum PassStage {

  /// <summary>The specialisations a module needs to be written at all, such as the arbitrary-precision integer of Python; before the rules (ADR 0300).</summary>
  Specialize,

  /// <summary>The rule fixpoint over the module as the frontend made it, recognition among the rules.</summary>
  Rules,

  /// <summary>The passes over DIR (#2212): the functions some pass wants are converted, optimized and structured back, before legalization.</summary>
  DataFlow,

  /// <summary>The passes over the module after the backend legalized it.</summary>
  ModulePasses,

  /// <summary>The passes over the syntax tree a backend built.</summary>
  Target

}

/// <summary>Whether a pass runs at <see cref="OptimizationLevel.None"/>.</summary>
public enum PassKind {

  /// <summary>An optimization: it runs from <see cref="OptimizationLevel.Default"/> on.</summary>
  Optional,

  /// <summary>Needed to represent the module on the target: it runs at every level unless <c>--disable-opt</c> names it.</summary>
  Required

}

/// <summary>A registered optimization number.</summary>
/// <param name="Id">The number, <c>O</c> and four digits.</param>
/// <param name="Name">What it does, as <c>--explain-opt</c> names it.</param>
/// <param name="Stage">The stage it runs in.</param>
/// <param name="Kind">Whether it runs at <see cref="OptimizationLevel.None"/>.</param>
public sealed record PassEntry(string Id, string Name, PassStage Stage, PassKind Kind);

/// <summary>
/// Every optimization number with its stage and kind (#157): the namespace <c>--disable-opt</c> takes,
/// and what decides whether a pass runs at a level. A number means one optimization: the target passes
/// of several backends that share a number are one entry, and a number registered again in another
/// stage or of another kind is refused.
/// </summary>
public sealed class PassRegistry {

  private readonly Dictionary<string, PassEntry> _byId = new(StringComparer.Ordinal);

  /// <summary>Makes a registry.</summary>
  /// <param name="entries">The entries; the first registration of a number names it.</param>
  /// <exception cref="ArgumentException">A number is malformed, or registered again in another stage or of another kind.</exception>
  public PassRegistry(IEnumerable<PassEntry> entries) {
    ArgumentNullException.ThrowIfNull(entries);
    foreach (var entry in entries) {
      if (!IrRule.IsId(entry.Id))
        throw new ArgumentException($"'{entry.Id}' is not an optimization number of the form O####.", nameof(entries));

      if (!this._byId.TryGetValue(entry.Id, out var known)) {
        this._byId.Add(entry.Id, entry);
        continue;
      }

      if (known.Stage != entry.Stage || known.Kind != entry.Kind)
        throw new ArgumentException($"{entry.Id} is registered twice: as {known.Kind} in stage {known.Stage} and as {entry.Kind} in stage {entry.Stage}.", nameof(entries));
    }

    this.Entries = [.. this._byId.Values.OrderBy(entry => entry.Stage).ThenBy(entry => entry.Id, StringComparer.Ordinal)];
  }

  /// <summary>
  /// The numbers of <c>Polypiler.Core.Optimize</c>: the specialisation of the Python integer and the
  /// resolution of the Python protocols, which the frontend does (both required),
  /// the rules of <see cref="RuleTable.Default"/>, the DIR passes of the DataFlow stage and the passes of <see cref="IrPassPipeline.Default"/>.
  /// The backends add their target passes with <see cref="With"/>.
  /// </summary>
  public static PassRegistry Core { get; } = new([
    new(PyIntSpecialization.Id, PyIntSpecialization.Name, PassStage.Specialize, PassKind.Required),
    new(PyProtocolResolution.Id, PyProtocolResolution.Name, PassStage.Specialize, PassKind.Required),
    .. RuleTable.Default.Rules.Select(rule => new PassEntry(rule.Id, rule.Name, PassStage.Rules, PassKind.Optional)),
    new(Saturation.O0602EqualitySaturation.Id, Saturation.O0602EqualitySaturation.Name, PassStage.Rules, PassKind.Optional),
    new(Optimizer.ValueTables.Id, Optimizer.ValueTables.Name, PassStage.Rules, PassKind.Optional),
    new(Optimizer.LoopNests.Id, Optimizer.LoopNests.Name, PassStage.Rules, PassKind.Optional),
    new(Optimizer.ModularSums.Id, Optimizer.ModularSums.Name, PassStage.Rules, PassKind.Optional),
    new(Optimizer.KnownSizes.Id, Optimizer.KnownSizes.Name, PassStage.Rules, PassKind.Optional),
    .. DataFlow.DataFlowStage.DefaultPasses.Select(pass => new PassEntry(pass.Id, pass.Name, PassStage.DataFlow, PassKind.Optional)),
    .. IrPassPipeline.Default.Passes.Select(pass => new PassEntry(pass.Id, pass.Name, PassStage.ModulePasses, PassKind.Optional))
  ]);

  /// <summary>The entries, in stage order and by number within a stage.</summary>
  public IReadOnlyList<PassEntry> Entries { get; }

  /// <summary>The numbers, in ordinal order.</summary>
  public IEnumerable<string> Ids => this._byId.Keys.Order(StringComparer.Ordinal);

  /// <summary>A registry of these entries and more.</summary>
  /// <param name="entries">The entries to add.</param>
  /// <returns>The new registry.</returns>
  /// <exception cref="ArgumentException">See the constructor.</exception>
  public PassRegistry With(IEnumerable<PassEntry> entries) => new([.. this.Entries, .. entries]);

  /// <summary>The entry of a number.</summary>
  /// <param name="id">The number.</param>
  /// <returns>The entry, or <see langword="null"/> for a number nothing registered.</returns>
  public PassEntry? Find(string id) => this._byId.GetValueOrDefault(id);

  /// <summary>Whether the pass of a number runs: it is registered, not disabled, and required or the level is not <see cref="OptimizationLevel.None"/>.</summary>
  /// <param name="id">The number.</param>
  /// <param name="level">The level of <c>--opt</c>.</param>
  /// <param name="disabled">The numbers of <c>--disable-opt</c>.</param>
  /// <returns><see langword="true"/> when the pass runs.</returns>
  public bool Runs(string id, OptimizationLevel level, IReadOnlySet<string> disabled)
    => this.Find(id) is { } entry && !disabled.Contains(id) && (entry.Kind == PassKind.Required || level != OptimizationLevel.None);

}
