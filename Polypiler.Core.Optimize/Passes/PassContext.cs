using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Passes;

/// <summary>
/// The analyses of the functions of a module for the passes over it (#157, #88): one
/// <see cref="AnalysisManager"/> per function, kept from pass to pass. After a pass changed a function,
/// its results are dropped except those the pass declared preserved (<see cref="IIrPass.Preserves"/>);
/// with <see cref="VerifyPreserved"/> each preserved result is computed again on the changed function
/// and compared with the cached one, a difference being <c>PLY0354</c>.
/// </summary>
public sealed class PassContext {

  private readonly Dictionary<string, AnalysisManager> _managers = new(StringComparer.Ordinal);
  private readonly Dictionary<string, Dictionary<AnalysisKey, Func<AnalysisManager, object?>>> _used = new(StringComparer.Ordinal);

  /// <summary>Makes the context of one run of the passes.</summary>
  /// <param name="verifyPreserved">Whether a result a pass declared preserved is checked against a fresh computation.</param>
  public PassContext(bool verifyPreserved) => this.VerifyPreserved = verifyPreserved;

  /// <summary>Whether a result a pass declared preserved is checked against a fresh computation after the pass.</summary>
  public bool VerifyPreserved { get; }

  /// <summary>The analyses of a function, as it is now.</summary>
  /// <param name="function">The function; a version of it the context has not seen yet drops every cached result.</param>
  /// <returns>Its manager.</returns>
  public AnalysisManager Analyses(IrFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    if (!this._managers.TryGetValue(function.Name, out var manager))
      return this._managers[function.Name] = new AnalysisManager(function);

    if (!ReferenceEquals(manager.Function, function)) {
      manager.Edit(function);
      manager.Invalidate(PreservedAnalyses.None);
    }

    return manager;
  }

  /// <summary>The result of an analysis of a function, cached until a pass changes the function without preserving it.</summary>
  /// <typeparam name="TResult">The result type.</typeparam>
  /// <param name="function">The function.</param>
  /// <param name="key">The analysis.</param>
  /// <returns>The result.</returns>
  public TResult Get<TResult>(IrFunction function, AnalysisKey<TResult> key) {
    ArgumentNullException.ThrowIfNull(key);
    var manager = this.Analyses(function);
    if (!this._used.TryGetValue(function.Name, out var used))
      this._used[function.Name] = used = [];
    used.TryAdd(key, analyses => analyses.Get(key));
    return manager.Get(key);
  }

  /// <summary>
  /// Brings the analyses up to the module a pass left: a function the pass changed keeps the results the
  /// pass preserved and drops the rest; a function it removed drops its manager.
  /// </summary>
  /// <param name="pass">The pass.</param>
  /// <param name="module">The module after it.</param>
  /// <exception cref="PreservationException">With <see cref="VerifyPreserved"/>: a result the pass declared preserved is not what the changed function gives.</exception>
  public void Settle(IIrPass pass, IrModule module) {
    ArgumentNullException.ThrowIfNull(pass);
    ArgumentNullException.ThrowIfNull(module);
    var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    foreach (var name in this._managers.Keys.Order(StringComparer.Ordinal).ToList()) {
      var manager = this._managers[name];
      if (!functions.TryGetValue(name, out var after)) {
        this._managers.Remove(name);
        this._used.Remove(name);
        continue;
      }

      if (ReferenceEquals(after, manager.Function))
        continue;

      var preserved = pass.Preserves;
      if (this.VerifyPreserved && this._used.TryGetValue(name, out var used))
        foreach (var (key, get) in used.OrderBy(entry => entry.Key.Name, StringComparer.Ordinal))
          if (manager.IsCached(key) && preserved.IsPreserved(key) && !Equals(get(manager), get(new AnalysisManager(after))))
            throw new PreservationException(pass.Id, key.Name, name);

      manager.Edit(after);
      manager.Invalidate(preserved);
    }
  }

}

/// <summary>
/// A pass declared an analysis preserved whose result the function it changed no longer gives (#157): an
/// internal error of the compiler, <c>PLY0354</c>.
/// </summary>
public sealed class PreservationException : InvalidOperationException {

  /// <summary><c>PLY0354</c>: a pass declared an analysis preserved but changed its result. Arguments: the pass, the analysis, the function.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Descriptor = new("PLY0354", DiagnosticSeverity.Error, ExitCode.InternalError,
    "pass '{0}' declared analysis '{1}' preserved but changed its result in '{2}'", "optimize.preserved-analysis");

  /// <summary>Makes the exception.</summary>
  /// <param name="pass">The optimization number of the pass.</param>
  /// <param name="analysis">The name of the analysis.</param>
  /// <param name="function">The function.</param>
  public PreservationException(string pass, string analysis, string function)
    : base($"pass '{pass}' declared analysis '{analysis}' preserved but changed its result in '{function}'") {
    this.Pass = pass;
    this.Analysis = analysis;
    this.Function = function;
  }

  /// <summary>The optimization number of the pass.</summary>
  public string Pass { get; }

  /// <summary>The name of the analysis.</summary>
  public string Analysis { get; }

  /// <summary>The function.</summary>
  public string Function { get; }

  /// <summary>The exception as the diagnostic <c>translate</c> would report.</summary>
  public Diagnostic Diagnostic => Diagnostic.Create(Descriptor, null, this.Pass, this.Analysis, this.Function);

}
