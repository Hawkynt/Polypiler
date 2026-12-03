using System;
using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Manager;

/// <summary>
/// The identity of an analysis a manager caches: its name and the analyses it is declared to depend on.
/// A key compares by identity - two keys of the same name are two analyses - and its name orders the
/// keys wherever an order is needed.
/// </summary>
public abstract class AnalysisKey {

  private readonly Func<IReadOnlyList<AnalysisKey>> _dependsOn;
  private IReadOnlyList<AnalysisKey>? _resolved;

  private protected AnalysisKey(string name, Func<IReadOnlyList<AnalysisKey>> dependsOn) {
    ArgumentException.ThrowIfNullOrWhiteSpace(name);
    ArgumentNullException.ThrowIfNull(dependsOn);
    this.Name = name;
    this._dependsOn = dependsOn;
  }

  /// <summary>The name of the analysis, which diagnostics quote.</summary>
  public string Name { get; }

  /// <summary>
  /// Whether the analysis reads only the shape of the function - which blocks there are and how they nest -
  /// and never the statements in them, so that <see cref="PreservedAnalyses.PreserveCfg"/> keeps it.
  /// </summary>
  public bool Cfg { get; init; }

  /// <summary>The analyses this one is declared to depend on, computed before it; read once, on first use.</summary>
  /// <exception cref="ArgumentException">The list holds <see langword="null"/>.</exception>
  public IReadOnlyList<AnalysisKey> DependsOn {
    get {
      if (this._resolved is not null)
        return this._resolved;

      IReadOnlyList<AnalysisKey> dependencies = [.. this._dependsOn() ?? []];
      foreach (var dependency in dependencies)
        if (dependency is null)
          throw new ArgumentException($"The dependencies of '{this.Name}' hold null.");

      return this._resolved = dependencies;
    }
  }

  /// <summary>The name of the analysis.</summary>
  /// <returns>The name.</returns>
  public override string ToString() => this.Name;

  /// <summary>Whether the key is an analysis of a module rather than of a function.</summary>
  internal abstract bool OfModule { get; }

  /// <summary>Computes the result for a subject of the manager's kind.</summary>
  internal abstract object? Run(object subject, object manager);

  private protected static Func<IReadOnlyList<AnalysisKey>> Fixed(AnalysisKey[] dependsOn) {
    ArgumentNullException.ThrowIfNull(dependsOn);
    IReadOnlyList<AnalysisKey> copy = [.. dependsOn];
    return () => copy;
  }

}

/// <summary>An analysis of one function and how to compute it; a manager computes it at most once per validity.</summary>
/// <typeparam name="TResult">The result of the analysis.</typeparam>
public sealed class AnalysisKey<TResult> : AnalysisKey {

  private readonly Func<IrFunction, AnalysisManager, TResult> _compute;

  /// <summary>Creates the key of an analysis.</summary>
  /// <param name="name">The name.</param>
  /// <param name="compute">Computes the result from the function; it may ask the manager for other analyses, which become its dependencies.</param>
  /// <param name="dependsOn">The analyses it is declared to depend on.</param>
  public AnalysisKey(string name, Func<IrFunction, AnalysisManager, TResult> compute, params AnalysisKey[] dependsOn) : this(name, compute, Fixed(dependsOn)) { }

  /// <summary>
  /// Creates the key of an analysis whose dependencies are named when they are first needed, so that two
  /// keys can name each other - a cycle every manager refuses with <c>PLY0303</c>.
  /// </summary>
  /// <param name="name">The name.</param>
  /// <param name="compute">Computes the result from the function.</param>
  /// <param name="dependsOn">Names the analyses it is declared to depend on.</param>
  public AnalysisKey(string name, Func<IrFunction, AnalysisManager, TResult> compute, Func<IReadOnlyList<AnalysisKey>> dependsOn) : base(name, dependsOn) {
    ArgumentNullException.ThrowIfNull(compute);
    this._compute = compute;
  }

  internal override bool OfModule => false;

  internal override object? Run(object subject, object manager) => this._compute((IrFunction)subject, (AnalysisManager)manager);

}

/// <summary>An analysis of a whole module and how to compute it.</summary>
/// <typeparam name="TResult">The result of the analysis.</typeparam>
public sealed class ModuleAnalysisKey<TResult> : AnalysisKey {

  private readonly Func<IrModule, ModuleAnalysisManager, TResult> _compute;

  /// <summary>Creates the key of a module analysis.</summary>
  /// <param name="name">The name.</param>
  /// <param name="compute">Computes the result from the module; it may ask the manager for other module analyses.</param>
  /// <param name="dependsOn">The module analyses it is declared to depend on.</param>
  public ModuleAnalysisKey(string name, Func<IrModule, ModuleAnalysisManager, TResult> compute, params AnalysisKey[] dependsOn) : base(name, Fixed(dependsOn)) {
    ArgumentNullException.ThrowIfNull(compute);
    this._compute = compute;
  }

  internal override bool OfModule => true;

  internal override object? Run(object subject, object manager) => this._compute((IrModule)subject, (ModuleAnalysisManager)manager);

}
