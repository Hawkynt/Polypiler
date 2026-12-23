using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Manager;

/// <summary>
/// The analyses of a module and the <see cref="AnalysisManager"/> of each of its functions (#90). A module
/// analysis is cached and invalidated like a function analysis; an edit of the module hands every function
/// manager its new function, and an invalidation reaches the module's results and every function's.
/// </summary>
public sealed class ModuleAnalysisManager {

  private readonly AnalysisCache _cache;
  private readonly Dictionary<string, AnalysisManager> _functions = new(StringComparer.Ordinal);
  private readonly AnalysisBudget _budget;

  /// <summary>Creates the manager of a module.</summary>
  /// <param name="module">The module.</param>
  /// <param name="budget">The budget of every function's fixed-point iteration; <see cref="AnalysisBudget.Default"/> when <see langword="null"/>.</param>
  /// <exception cref="ArgumentOutOfRangeException">A limit of the budget is out of range.</exception>
  public ModuleAnalysisManager(IrModule module, AnalysisBudget? budget = null) {
    ArgumentNullException.ThrowIfNull(module);
    this._budget = budget ?? AnalysisBudget.Default;
    this._budget.Validate();
    this.Module = module;
    this._cache = new AnalysisCache(key => key.Subject == typeof(IrModule), "module") { CheckStaleReads = AnalysisManager.CheckStaleReadsByDefault, Subject = module.Name };
  }

  /// <summary>The module as the last <see cref="Edit"/> left it.</summary>
  public IrModule Module { get; private set; }

  /// <summary>Whether reading a result between an edit and its invalidation fails with <c>PLY0304</c>, here and in every function manager made after it is set.</summary>
  public bool CheckStaleReads {
    get => this._cache.CheckStaleReads;
    init => this._cache.CheckStaleReads = value;
  }

  /// <summary>The manager of a function of the module, made on first use.</summary>
  /// <param name="name">The name of the function.</param>
  /// <returns>The manager.</returns>
  /// <exception cref="KeyNotFoundException">The module has no function of that name.</exception>
  public AnalysisManager For(string name) {
    ArgumentNullException.ThrowIfNull(name);
    if (this._functions.TryGetValue(name, out var manager))
      return manager;

    var function = this.Module.Functions.FirstOrDefault(function => function.Name == name) ?? throw new KeyNotFoundException($"'{this.Module.Name}' has no function '{name}'.");
    return this._functions[name] = new AnalysisManager(function, this._budget) { CheckStaleReads = this.CheckStaleReads };
  }

  /// <summary>Registers module analysis keys ahead of use.</summary>
  /// <param name="keys">The keys.</param>
  /// <exception cref="FactException">PLY0303: the declared dependencies form a cycle.</exception>
  /// <exception cref="ArgumentException">A key is an analysis of a function.</exception>
  public void Register(params AnalysisKey[] keys) {
    ArgumentNullException.ThrowIfNull(keys);
    this._cache.Register(keys);
  }

  /// <summary>The result of a module analysis: cached, or computed now and cached.</summary>
  /// <typeparam name="TResult">The result type.</typeparam>
  /// <param name="key">The analysis.</param>
  /// <returns>The result.</returns>
  /// <exception cref="FactException">PLY0303 for a dependency cycle; PLY0304 for a stale read.</exception>
  public TResult Get<TResult>(ModuleAnalysisKey<TResult> key) {
    ArgumentNullException.ThrowIfNull(key);
    return (TResult)this._cache.Get(key, this.Module, this)!;
  }

  /// <summary>Whether the result of a module analysis is cached.</summary>
  /// <param name="key">The analysis.</param>
  /// <returns><see langword="true"/> when it is.</returns>
  public bool IsCached(AnalysisKey key) => this._cache.IsCached(key);

  /// <summary>
  /// The module changed: the manager takes the new one and hands each function manager its new function;
  /// the manager of a function the module no longer has is dropped. Results are stale until <see cref="Invalidate"/>.
  /// </summary>
  /// <param name="module">The module after the change.</param>
  public void Edit(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    this.Module = module;
    this._cache.Subject = module.Name;
    this._cache.Change();
    foreach (var (name, manager) in this._functions.ToList()) {
      var function = module.Functions.FirstOrDefault(function => function.Name == name);
      if (function is null)
        this._functions.Remove(name);
      else if (!ReferenceEquals(function, manager.Function))
        manager.Edit(function);
    }
  }

  /// <summary>Invalidates the module's results and every function manager's with the same set; acknowledges an edit.</summary>
  /// <param name="preserved">What the pass preserved.</param>
  /// <returns>The module analyses dropped, in the order of their names.</returns>
  public IReadOnlyList<AnalysisKey> Invalidate(PreservedAnalyses preserved) {
    var dropped = this._cache.Invalidate(preserved);
    foreach (var manager in this._functions.Values)
      manager.Invalidate(preserved);

    return dropped;
  }

  /// <summary>Drops every result of the module and of its functions.</summary>
  public void Clear() {
    this._cache.Clear();
    foreach (var manager in this._functions.Values)
      manager.Clear();
  }

}
