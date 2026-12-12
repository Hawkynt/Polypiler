using System;
using System.Collections.Generic;

namespace Polypiler.Core.Analysis.Manager;

/// <summary>
/// The analyses of one subject that is neither a function nor a module of the tree, such as a function of the
/// data-flow IR (#2211): the cache of <see cref="AnalysisManager"/> - computed lazily, each after its
/// dependencies, cached until a pass declares them invalid, <c>PLY0303</c> for a cycle and <c>PLY0304</c> for
/// a stale read - without the fact facade, which speaks of tree expressions. A subject that changes in place
/// is handed to <see cref="Edit"/> again, so that its results are stale until <see cref="Invalidate"/>.
/// </summary>
/// <typeparam name="TSubject">What the analyses read.</typeparam>
public sealed class SubjectAnalysisManager<TSubject> where TSubject : class {

  private readonly AnalysisCache _cache;

  /// <summary>Creates the manager of a subject.</summary>
  /// <param name="subject">The subject.</param>
  /// <param name="name">The name of the subject, which <c>PLY0304</c> quotes.</param>
  public SubjectAnalysisManager(TSubject subject, string name) {
    ArgumentNullException.ThrowIfNull(subject);
    ArgumentNullException.ThrowIfNull(name);
    this.Subject = subject;
    this._cache = new AnalysisCache(key => key.Subject == typeof(TSubject), typeof(TSubject).Name) {
      CheckStaleReads = AnalysisManager.CheckStaleReadsByDefault,
      Subject = name
    };
  }

  /// <summary>The subject as the last <see cref="Edit"/> left it.</summary>
  public TSubject Subject { get; private set; }

  /// <summary>Whether reading a result between an edit and its invalidation fails with <c>PLY0304</c>.</summary>
  public bool CheckStaleReads {
    get => this._cache.CheckStaleReads;
    init => this._cache.CheckStaleReads = value;
  }

  /// <summary>The number of analysis results computed so far.</summary>
  public long Computations => this._cache.Computations;

  /// <summary>Registers keys ahead of use, so that a cycle among their declared dependencies is found before anything runs.</summary>
  /// <param name="keys">The keys.</param>
  /// <exception cref="FactException">PLY0303: the declared dependencies form a cycle.</exception>
  /// <exception cref="ArgumentException">A key analyses another kind of subject.</exception>
  public void Register(params AnalysisKey[] keys) {
    ArgumentNullException.ThrowIfNull(keys);
    this._cache.Register(keys);
  }

  /// <summary>The result of an analysis: cached, or computed now - after its declared dependencies - and cached.</summary>
  /// <typeparam name="TResult">The result type.</typeparam>
  /// <param name="key">The analysis.</param>
  /// <returns>The result.</returns>
  /// <exception cref="FactException">PLY0303 for a dependency cycle; PLY0304 for a stale read.</exception>
  public TResult Get<TResult>(SubjectAnalysisKey<TSubject, TResult> key) {
    ArgumentNullException.ThrowIfNull(key);
    return (TResult)this._cache.Get(key, this.Subject, this)!;
  }

  /// <summary>Whether the result of an analysis is cached.</summary>
  /// <param name="key">The analysis.</param>
  /// <returns><see langword="true"/> when it is.</returns>
  public bool IsCached(AnalysisKey key) => this._cache.IsCached(key);

  /// <summary>The subject changed: the manager takes it, the same object or a new one; every result is stale until <see cref="Invalidate"/>.</summary>
  /// <param name="subject">The subject after the change.</param>
  public void Edit(TSubject subject) {
    ArgumentNullException.ThrowIfNull(subject);
    this.Subject = subject;
    this._cache.Change();
  }

  /// <summary>Drops every result the set does not preserve and every result depending on a dropped one; acknowledges an edit.</summary>
  /// <param name="preserved">What the pass preserved.</param>
  /// <returns>The analyses dropped, in the order of their names.</returns>
  public IReadOnlyList<AnalysisKey> Invalidate(PreservedAnalyses preserved) => this._cache.Invalidate(preserved);

}
