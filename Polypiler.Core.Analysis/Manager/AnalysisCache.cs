using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Analysis.Manager;

/// <summary>
/// The cache both managers keep (converted from PB-Compiler's <c>IrAnalysisManager</c>): results computed
/// lazily, the dependencies of each - declared ones and those its computation asked for - so that dropping
/// a result drops everything derived from it, the cycle check of the declared dependencies (PLY0303) and
/// the stale-read check (PLY0304): a result computed before the IR changed may not be read until an
/// invalidation acknowledged the change.
/// </summary>
internal sealed class AnalysisCache {

  private readonly Func<AnalysisKey, bool> _accepts;
  private readonly string _kind;
  private readonly Dictionary<AnalysisKey, Entry> _entries = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<AnalysisKey> _registered = new(ReferenceEqualityComparer.Instance);
  private readonly List<AnalysisKey> _computing = [];
  private int _version;

  /// <summary>Creates an empty cache.</summary>
  /// <param name="accepts">Whether a key is an analysis of the manager's kind.</param>
  /// <param name="kind">The kind, <c>function</c> or <c>module</c>, for messages.</param>
  public AnalysisCache(Func<AnalysisKey, bool> accepts, string kind) {
    this._accepts = accepts;
    this._kind = kind;
  }

  /// <summary>Whether reading a result computed before an unacknowledged change fails with PLY0304.</summary>
  public bool CheckStaleReads { get; set; }

  /// <summary>The name of what is analysed, for PLY0304.</summary>
  public string Subject { get; set; } = "";

  /// <summary>Whether the IR changed since the last invalidation.</summary>
  public bool Changed { get; private set; }

  /// <summary>The number of results computed so far, for the measurements.</summary>
  public long Computations { get; private set; }

  /// <summary>Registers keys: checks that each is of the manager's kind and that their declared dependencies form no cycle.</summary>
  /// <exception cref="FactException">PLY0303: the declared dependencies form a cycle.</exception>
  public void Register(IReadOnlyList<AnalysisKey> keys) {
    if (keys.Any(key => key is null))
      throw new ArgumentNullException(nameof(keys), "A key is null.");

    var path = new List<AnalysisKey>();
    foreach (var key in keys.OrderBy(key => key.Name, StringComparer.Ordinal))
      this.Visit(key, path);
  }

  private void Visit(AnalysisKey key, List<AnalysisKey> path) {
    if (this._registered.Contains(key))
      return;

    if (!this._accepts(key))
      throw new ArgumentException($"'{key.Name}' is not an analysis of a {this._kind}.", nameof(key));

    var at = path.FindIndex(other => ReferenceEquals(other, key));
    if (at >= 0)
      throw Cycle([.. path.Skip(at), key]);

    path.Add(key);
    foreach (var dependency in key.DependsOn.OrderBy(dependency => dependency.Name, StringComparer.Ordinal))
      this.Visit(dependency, path);

    path.RemoveAt(path.Count - 1);
    this._registered.Add(key);
  }

  private static FactException Cycle(IEnumerable<AnalysisKey> path)
    => new(Diagnostic.Create(AnalysisDiagnostics.Cycle, null, path.First().Name, string.Join(" -> ", path.Select(key => key.Name))));

  /// <summary>The result of an analysis: cached, or computed after its declared dependencies and then cached.</summary>
  /// <exception cref="FactException">PLY0303 for a cycle; PLY0304 for a stale read.</exception>
  public object? Get(AnalysisKey key, object subject, object manager) {
    this.Register([key]);
    if (this._computing.Count > 0) {
      var consumer = this._computing[^1];
      if (!ReferenceEquals(consumer, key))
        this._entries[consumer].Dependencies.Add(key);
    }

    if (this._entries.TryGetValue(key, out var entry) && entry.Computed) {
      if (this.CheckStaleReads && entry.Version != this._version)
        throw new FactException(Diagnostic.Create(AnalysisDiagnostics.Stale, null, key.Name, this.Subject));

      return entry.Result;
    }

    var at = this._computing.FindIndex(other => ReferenceEquals(other, key));
    if (at >= 0)
      throw Cycle([.. this._computing.Skip(at), key]);

    entry = new Entry(this._version, key.DependsOn);
    this._entries[key] = entry;
    this._computing.Add(key);
    try {
      foreach (var dependency in key.DependsOn)
        this.Get(dependency, subject, manager);

      entry.Result = key.Run(subject, manager);
      entry.Computed = true;
      ++this.Computations;
      return entry.Result;
    } catch {
      this._entries.Remove(key);
      throw;
    } finally {
      this._computing.RemoveAt(this._computing.Count - 1);
    }
  }

  /// <summary>Whether a result is cached.</summary>
  public bool IsCached(AnalysisKey key) {
    ArgumentNullException.ThrowIfNull(key);
    return this._entries.TryGetValue(key, out var entry) && entry.Computed;
  }

  /// <summary>Records that the IR changed: every cached result is stale until an invalidation acknowledges the change.</summary>
  public void Change() {
    ++this._version;
    this.Changed = true;
  }

  /// <summary>
  /// Drops every result the set does not preserve and, transitively, every result depending on a dropped
  /// one; acknowledges a change of the IR for what stays.
  /// </summary>
  /// <returns>The keys dropped.</returns>
  public IReadOnlyList<AnalysisKey> Invalidate(PreservedAnalyses preserved) {
    ArgumentNullException.ThrowIfNull(preserved);
    var dropped = new HashSet<AnalysisKey>(this._entries.Keys.Where(key => !preserved.IsPreserved(key)), ReferenceEqualityComparer.Instance);
    for (var changed = true; changed;) {
      changed = false;
      foreach (var (key, entry) in this._entries)
        if (!dropped.Contains(key) && entry.Dependencies.Overlaps(dropped))
          changed |= dropped.Add(key);
    }

    foreach (var key in dropped)
      this._entries.Remove(key);

    foreach (var entry in this._entries.Values)
      entry.Version = this._version;

    this.Changed = false;
    return [.. dropped.OrderBy(key => key.Name, StringComparer.Ordinal)];
  }

  /// <summary>Drops every result and acknowledges a change of the IR.</summary>
  public void Clear() {
    this._entries.Clear();
    this.Changed = false;
  }

  private sealed class Entry(int version, IEnumerable<AnalysisKey> declared) {
    public int Version { get; set; } = version;
    public HashSet<AnalysisKey> Dependencies { get; } = new(declared, ReferenceEqualityComparer.Instance);
    public object? Result { get; set; }
    public bool Computed { get; set; }
  }

}
