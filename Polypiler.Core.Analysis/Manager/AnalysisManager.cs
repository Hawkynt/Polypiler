using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.Manager;

/// <summary>
/// The analyses of one function (#90): computed lazily, each after its dependencies, cached until a pass
/// declares them invalid. The IR is immutable, so a pass that changes a function hands the manager the
/// new one with <see cref="Edit"/> and then says what survived: <see cref="Invalidate"/> drops every result
/// the pass did not preserve and everything derived from it, <see cref="InvalidateValue"/> and
/// <see cref="InvalidateRegion"/> drop the cached facts of <see cref="Facts"/> that rest on a changed
/// variable or on changed memory and keep the rest. Reading a result between an edit and the invalidation
/// that acknowledges it is a stale read: <c>PLY0304</c> when <see cref="CheckStaleReads"/> is on, as it is
/// in a debug build.
/// </summary>
public sealed class AnalysisManager {

  private readonly AnalysisCache _cache;
  private readonly List<Action<ValueFacts>> _providers = [];
  private readonly Dictionary<FactKey, CachedFact> _facts = [];
  private IAliasOracle? _alias;
  private ValueFacts? _facade;
  private Influence? _influence;

  /// <summary>Creates the manager of a function.</summary>
  /// <param name="function">The function.</param>
  /// <param name="budget">The budget of the fixed-point iteration; <see cref="AnalysisBudget.Default"/> when <see langword="null"/>.</param>
  /// <exception cref="ArgumentOutOfRangeException">A limit of the budget is out of range.</exception>
  public AnalysisManager(IrFunction function, AnalysisBudget? budget = null) {
    ArgumentNullException.ThrowIfNull(function);
    this.Function = function;
    this.Scheduler = new FixedPointScheduler(budget ?? AnalysisBudget.Default);
    this._cache = new AnalysisCache(key => key.Subject == typeof(IrFunction), "function") {
      CheckStaleReads = CheckStaleReadsByDefault,
      Subject = function.Name
    };
  }

  /// <summary>Whether a manager checks for stale reads unless told otherwise: in a debug build of the analyses, yes.</summary>
  public static bool CheckStaleReadsByDefault =>
#if DEBUG
    true;
#else
    false;
#endif

  /// <summary>The function as the last <see cref="Edit"/> left it.</summary>
  public IrFunction Function { get; private set; }

  /// <summary>The scheduler the analyses of this function iterate with.</summary>
  public FixedPointScheduler Scheduler { get; }

  /// <summary>Whether reading a result between an edit and its invalidation fails with <c>PLY0304</c>.</summary>
  public bool CheckStaleReads {
    get => this._cache.CheckStaleReads;
    init => this._cache.CheckStaleReads = value;
  }

  /// <summary>The number of analysis results computed so far.</summary>
  public long Computations => this._cache.Computations;

  /// <summary>The number of facts <see cref="Facts"/> answered from the cache rather than from a provider.</summary>
  public long FactHits { get; private set; }

  /// <summary>
  /// The fact facade of the function, bound to the providers of <see cref="Provide{TFact}"/>: each answer
  /// is cached per domain, value and point, and comes from the provider the manager computes.
  /// </summary>
  public ValueFacts Facts {
    get {
      if (this._facade is not null)
        return this._facade;

      var facade = new ValueFacts(this.Function);
      foreach (var add in this._providers)
        add(facade);

      return this._facade = facade;
    }
  }

  /// <summary>Registers keys ahead of use, so that a cycle among their declared dependencies is found before anything runs.</summary>
  /// <param name="keys">The keys.</param>
  /// <exception cref="FactException">PLY0303: the declared dependencies form a cycle.</exception>
  /// <exception cref="ArgumentException">A key is an analysis of a module.</exception>
  public void Register(params AnalysisKey[] keys) {
    ArgumentNullException.ThrowIfNull(keys);
    this._cache.Register(keys);
  }

  /// <summary>The result of an analysis: cached, or computed now - after its declared dependencies - and cached.</summary>
  /// <typeparam name="TResult">The result type.</typeparam>
  /// <param name="key">The analysis.</param>
  /// <returns>The result.</returns>
  /// <exception cref="FactException">PLY0303 for a dependency cycle; PLY0304 for a stale read.</exception>
  /// <remarks>An exception of the computation propagates and leaves nothing cached.</remarks>
  public TResult Get<TResult>(AnalysisKey<TResult> key) {
    ArgumentNullException.ThrowIfNull(key);
    return (TResult)this._cache.Get(key, this.Function, this)!;
  }

  /// <summary>Whether the result of an analysis is cached.</summary>
  /// <param name="key">The analysis.</param>
  /// <returns><see langword="true"/> when it is.</returns>
  public bool IsCached(AnalysisKey key) => this._cache.IsCached(key);

  /// <summary>Makes an analysis the provider of a domain for <see cref="Facts"/>.</summary>
  /// <typeparam name="TFact">The fact type of the domain.</typeparam>
  /// <param name="key">The analysis whose result is the provider.</param>
  /// <returns>The manager, for chaining.</returns>
  /// <exception cref="InvalidOperationException">The domain has a provider already.</exception>
  public AnalysisManager Provide<TFact>(AnalysisKey<IFactProvider<TFact>> key) where TFact : IFact<TFact> {
    ArgumentNullException.ThrowIfNull(key);
    this.Register(key);
    var provider = new CachedProvider<TFact>(this, key);
    this.Facts.Add(provider);
    this._providers.Add(facade => facade.Add(provider));
    return this;
  }

  /// <summary>Uses an alias oracle to decide which memory-dependent facts a region invalidation drops.</summary>
  /// <param name="oracle">The oracle.</param>
  /// <returns>The manager, for chaining.</returns>
  public AnalysisManager UseAlias(IAliasOracle oracle) {
    ArgumentNullException.ThrowIfNull(oracle);
    this._alias = oracle;
    return this;
  }

  /// <summary>Whether a fact of a value at a point is cached.</summary>
  /// <typeparam name="TFact">The fact type of the domain.</typeparam>
  /// <param name="value">The value.</param>
  /// <param name="point">The point.</param>
  /// <returns><see langword="true"/> when it is.</returns>
  public bool IsCached<TFact>(IrExpr value, ProgramPoint point) where TFact : IFact<TFact> {
    ArgumentNullException.ThrowIfNull(value);
    return this._facts.ContainsKey(new FactKey(typeof(TFact), value, point));
  }

  /// <summary>
  /// The function changed: the manager takes the new one. Cached facts at points of blocks the new function
  /// no longer holds are dropped; every other result is stale until <see cref="Invalidate"/> acknowledges the change.
  /// </summary>
  /// <param name="function">The function after the change.</param>
  public void Edit(IrFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    this.Function = function;
    this._cache.Subject = function.Name;
    this._cache.Change();
    this._facade = null;
    this._influence = null;
    var layout = new FunctionLayout(function);
    foreach (var key in this._facts.Keys.Where(key => !layout.Contains(key.Point.Block)).ToList())
      this._facts.Remove(key);
  }

  /// <summary>Drops every result the set does not preserve and every result depending on a dropped one; acknowledges an edit.</summary>
  /// <param name="preserved">What the pass preserved.</param>
  /// <returns>The analyses dropped, in the order of their names.</returns>
  public IReadOnlyList<AnalysisKey> Invalidate(PreservedAnalyses preserved) => this._cache.Invalidate(preserved);

  /// <summary>
  /// Drops the cached facts of a variable and of every value whose fact may rest on it - written from it,
  /// directly or through others, or steered by a condition that reads it - and keeps all other facts.
  /// </summary>
  /// <param name="value">The variable whose definition changed.</param>
  /// <returns>The number of facts dropped.</returns>
  public int InvalidateValue(IrLocal value) {
    ArgumentNullException.ThrowIfNull(value);
    return this.Drop(fact => fact.Variables.Contains(value));
  }

  /// <summary>
  /// Drops the cached facts that rest on memory a store may have changed - those whose region the alias
  /// oracle says may overlap, every memory-dependent fact without an oracle - and keeps the facts of pure
  /// arithmetic (PRD §17.2).
  /// </summary>
  /// <param name="region">The memory written.</param>
  /// <returns>The number of facts dropped.</returns>
  public int InvalidateRegion(MemoryRegion region) {
    ArgumentNullException.ThrowIfNull(region);
    return this.Drop(fact => fact.Regions.Any(read => this.MayOverlap(read, region)));
  }

  /// <summary>Drops every result and every fact; acknowledges an edit.</summary>
  public void Clear() {
    this._cache.Clear();
    this._facts.Clear();
  }

  private bool MayOverlap(MemoryRegion read, MemoryRegion written)
    => read.IsUnknown || written.IsUnknown || this._alias?.MayOverlap(read, written) != false;

  private int Drop(Func<CachedFact, bool> rests) {
    var dropped = this._facts.Where(pair => rests(pair.Value)).Select(pair => pair.Key).ToList();
    foreach (var key in dropped)
      this._facts.Remove(key);

    return dropped.Count;
  }

  private TFact Fact<TFact>(AnalysisKey<IFactProvider<TFact>> key, IrExpr value, ProgramPoint point) where TFact : IFact<TFact> {
    var at = new FactKey(typeof(TFact), value, point);
    if (this._facts.TryGetValue(at, out var cached)) {
      if (this.CheckStaleReads && this._cache.Changed)
        throw new FactException(Diagnostic.Create(AnalysisDiagnostics.Stale, null, key.Name, this.Function.Name));

      ++this.FactHits;
      return (TFact)cached.Fact;
    }

    var fact = this.Get(key).At(value, point);
    var (variables, regions) = (this._influence ??= new Influence(this.Function)).Of(value);
    this._facts[at] = new CachedFact(fact, variables, regions);
    return fact;
  }

  private readonly record struct FactKey(Type Domain, IrExpr Value, ProgramPoint Point);

  private sealed record CachedFact(object Fact, IReadOnlySet<IrLocal> Variables, IReadOnlySet<MemoryRegion> Regions);

  /// <summary>A provider of the facade that answers from the manager's cache and computes through the manager.</summary>
  private sealed class CachedProvider<TFact>(AnalysisManager manager, AnalysisKey<IFactProvider<TFact>> key) : IFactProvider<TFact>, IComparisonDecider where TFact : IFact<TFact> {

    public TFact At(IrExpr value, ProgramPoint point) => manager.Fact(key, value, point);

    public FactExplanation Explain(IrExpr value, ProgramPoint point) => manager.Get(key).Explain(value, point);

    public Truth Decide(IrExpr comparison, ProgramPoint point) => manager.Get(key) is IComparisonDecider decider ? decider.Decide(comparison, point) : Truth.Unknown;

  }

}
