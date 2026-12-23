using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Optimize.Passes;

/// <summary>
/// A pass over a legalized module: what runs after a backend bound the helpers a module uses into it
/// and before the backend writes it, so that a helper is optimised like the code that calls it. A
/// pass shares the namespace of optimization numbers with the rules and the target passes.
/// </summary>
public interface IIrPass {

  /// <summary>The optimization number, such as <c>O0006</c>.</summary>
  string Id { get; }

  /// <summary>What the pass does, as <c>--explain-opt</c> names it.</summary>
  string Name { get; }

  /// <summary>Runs the pass once over the functions of a module it is to look at.</summary>
  /// <param name="module">The module.</param>
  /// <param name="scope">Whether the pass looks at a function; inlining, which brings a helper into a function, looks at every one.</param>
  /// <param name="applied">Receives every change: the function and the position of the statement it was made at.</param>
  /// <returns>The module, the same object when nothing changed.</returns>
  IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<string, string> applied);

  /// <summary>Runs the pass once, with the analyses of the functions (#157): a pass that asks for none runs as <see cref="Run(IrModule, Func{IrFunction, bool}, Action{string, string})"/>.</summary>
  /// <param name="module">The module.</param>
  /// <param name="scope">Whether the pass looks at a function.</param>
  /// <param name="applied">Receives every change.</param>
  /// <param name="context">The analyses of the functions, kept from pass to pass.</param>
  /// <returns>The module, the same object when nothing changed.</returns>
  IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<string, string> applied, PassContext context) => this.Run(module, scope, applied);

  /// <summary>The analyses whose results stay valid for a function the pass changed; none unless the pass says so.</summary>
  PreservedAnalyses Preserves => PreservedAnalyses.None;

}

/// <summary>
/// The passes that run over a legalized module, in table order, round after round until a round
/// changes nothing or <see cref="RoundLimit"/> rounds have run: specialisation for the function values
/// passed (O0463), inlining (O0006), propagation of the literal every call passes a parameter into the
/// function (O0380), localization of a global only one function uses (O0389), constant propagation
/// (O0003), constant folding (O0001), compile-time evaluation of pure calls (O0002), merging of
/// identical calls (O0464), dead-code removal (O0005), full unrolling (O0023) and joint module-wide
/// dead function/global elimination (O0381/O0383). Each makes work for the next -
/// a lifted lambda and the copy of its
/// callee are direct calls to inline, an inlined helper has constant parameters, a constant condition
/// a dead branch, an unrolled loop constant indices - and none of them changes what a module computes,
/// its traps and the point they happen at included. The passes that work from the effect summaries of
/// the functions (<see cref="IrEffects"/>) - merging and evaluation - and the two that look across the
/// calls of the module - O0380 and O0389 - look at every function, as specialisation and inlining
/// do; the others at the functions legalization copied in from the libraries, the functions
/// specialisation made and every function one of those changed; the rest of the program stays as the frontend made it. The last round only cleans up:
/// specialisation, inlining and unrolling, which make code, sit it out, so that what they made in the
/// round before is propagated, folded and removed. After the first round the passes look only at the
/// functions the round before changed and at their callers.
/// </summary>
public sealed class IrPassPipeline {

  /// <summary>The most rounds over a module.</summary>
  public const int RoundLimit = 6;

  /// <summary>The pipeline of <c>translate</c>.</summary>
  public static IrPassPipeline Default { get; } = new([
    new O0463LambdaSpecialisation(), new O0006Inlining(), new O0380ArgumentConstantPropagation(), new O0389GlobalLocalization(), new O0003ConstantPropagation(), new O0001ConstantFolding(), new O0002CallEvaluation(), new O0464CallMerging(),
    new O0005DeadCode(), new O0023Unrolling(), new DeadFunctionElimination(), new DeadGlobalElimination()
  ]);

  /// <summary>Makes a pipeline of passes.</summary>
  /// <param name="passes">The passes, in the order they run.</param>
  /// <exception cref="ArgumentException">Two passes have the same number.</exception>
  public IrPassPipeline(IEnumerable<IIrPass> passes) {
    this.Passes = [.. passes];
    if (this.Passes.Select(pass => pass.Id).Distinct(StringComparer.Ordinal).Count() != this.Passes.Count)
      throw new ArgumentException("Two passes have the same optimization number.", nameof(passes));
  }

  /// <summary>The passes, in the order they run.</summary>
  public IReadOnlyList<IIrPass> Passes { get; }

  /// <summary>The numbers of the passes, in order.</summary>
  public IEnumerable<string> Ids => this.Passes.Select(pass => pass.Id);

  /// <summary>Runs the passes the options let run over a module.</summary>
  /// <param name="module">A legalized module.</param>
  /// <param name="options">The level, which runs none at <see cref="OptimizationLevel.None"/>, and the numbers that do not run.</param>
  /// <returns>
  /// The module, every change in the order the changes were made, and the notes of the passes, each
  /// once, followed by the class of every function of a scope: what it captures and what it does.
  /// </returns>
  /// <exception cref="InvalidOperationException">With <see cref="OptimizerOptions.Verify"/>: a pass left the module ill-typed.</exception>
  public OptimizationResult Run(IrModule module, OptimizerOptions options) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(options);
    var applications = new List<RuleApplication>();
    var notes = new List<string>();
    var remarks = new List<RewriteRemark>();
    var validations = new List<RewriteValidation>();
    // A block value legalization left is one the target has no form for, and the module is refused (#1994): no pass looks into one.
    if (options.Level == OptimizationLevel.None || module.Functions.Any(IrBlockValues.Holds))
      return new(module, applications);

    var passes = this.Passes.Where(pass => !options.Disabled.Contains(pass.Id)).ToList();
    var jointSweep = passes.Any(pass => pass is DeadFunctionElimination) && passes.Any(pass => pass is DeadGlobalElimination);
    var scope = module.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal);
    HashSet<string>? dirty = null;
    var analyses = new PassContext(options.VerifyPreserved);
    // A look at a function costs its size; a pass looks at a function only while the look fits in what
    // is left of the function's budget, which is set by its size when the stage first meets it.
    var budgets = new Dictionary<string, long>(StringComparer.Ordinal);
    var spent = new Dictionary<string, long>(StringComparer.Ordinal);
    var exhausted = new HashSet<string>(StringComparer.Ordinal);
    var stops = new List<OptimizationStop>();
    var changed = false;
    for (var round = 0; round < RoundLimit; ++round) {
      var before = applications.Count;
      var start = module.Functions;
      foreach (var pass in passes) {
        if (jointSweep && pass is DeadFunctionElimination)
          continue;

        if (round == RoundLimit - 1 && pass is O0463LambdaSpecialisation or O0006Inlining or O0023Unrolling)
          continue;

        var everywhere = pass is O0463LambdaSpecialisation or O0006Inlining or O0464CallMerging or O0002CallEvaluation
          or O0380ArgumentConstantPropagation or O0389GlobalLocalization;
        bool Looked(IrFunction function) => (dirty is null || dirty.Contains(function.Name)) && (everywhere || scope.Contains(function.Name)) && Afforded(function);
        void Applied(string function, string position) {
          applications.Add(new(pass.Id, pass.Name, function, position));
          Remark(new AppliedRemark(pass.Id, new(function, position), null));
          if (everywhere)
            scope.Add(function);
        }

        var previous = module.Functions;
        var existing = module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
        module = pass switch {
          O0463LambdaSpecialisation specialisation => specialisation.Run(module, Looked, Applied, Note, Remark),
          O0002CallEvaluation evaluation => evaluation.Run(module, Looked, Applied, Note, Remark),
          O0380ArgumentConstantPropagation arguments => arguments.Run(module, Looked, Applied, Note),
          O0389GlobalLocalization globals => globals.Run(module, Looked, Applied, Note),
          DeadFunctionElimination elimination => elimination.Run(module, Looked, Applied, Note, options.Roots, Remark),
          DeadGlobalElimination elimination => elimination.Run(module, Looked, Applied, Note, options.Roots, options.GlobalRoots,
            jointSweep ? Swept : null, Remark),
          _ => pass.Run(module, Looked, Applied, analyses)
        };
        if (options.Verify)
          Verify(pass, previous, module);
        if (options.ValidateRewrites is { } validator)
          validations.AddRange(Validate(validator, pass, previous, module, options));
        analyses.Settle(pass, module);
        // What specialisation made - lifted lambdas and copies - is looked at like the helpers.
        scope.UnionWith(module.Functions.Select(function => function.Name).Where(name => !existing.Contains(name)));
      }

      changed = applications.Count > before;
      if (!changed)
        break;

      dirty = Dirty(start, module.Functions);
    }

    if (changed)
      stops.Add(OptimizationStop.Cap(OptimizationStop.ModulePassesStage, RoundLimit));

    var classes = module.ScopeFunctions.Select(Classification).ToList();
    foreach (var known in classes)
      Note(known);

    return new(module, applications) { Notes = notes, Remarks = remarks, Information = classes, Stops = stops, Validations = validations };

    bool Afforded(IrFunction function) {
      if (exhausted.Contains(function.Name))
        return false;

      var budget = budgets.TryGetValue(function.Name, out var known) ? known : budgets[function.Name] = options.Budget.For(function);
      var total = spent.GetValueOrDefault(function.Name) + IrPassSupport.Size(function.Body);
      if (total <= budget) {
        spent[function.Name] = total;
        return true;
      }

      exhausted.Add(function.Name);
      stops.Add(OptimizationStop.Budget(OptimizationStop.ModulePassesStage, function.Name));
      return false;
    }

    // The joint sweep removes dead functions as it removes dead globals: O0381's applications, recorded as its own.
    void Swept(string function, string position) {
      applications.Add(new("O0381", "dead function elimination", function, position));
      Remark(new AppliedRemark("O0381", new(function, position), null));
    }

    void Note(string note) {
      if (!notes.Contains(note))
        notes.Add(note);
    }

    // A pass that proves what it applied says so after the pipeline recorded the application: the proof takes its place.
    void Remark(RewriteRemark remark) {
      var plain = remark is AppliedRemark { Proof: not null } proven
        ? remarks.FindIndex(other => other is AppliedRemark { Proof: null } applied && applied.Rule == proven.Rule && applied.Site == proven.Site) : -1;
      if (plain >= 0)
        remarks[plain] = remark;
      else if (!remarks.Contains(remark))
        remarks.Add(remark);
    }
  }

  /// <summary>The class of a function of a scope as <c>--explain-opt</c> writes it: its name, its scope, what it captures, what it does.</summary>
  private static string Classification(IrScopeFunction known)
    => $"O0463 lambda specialisation: '{known.Name}' of '{known.Scope}' is {(known.Class == IrCaptureClass.Static ? "static" : "capturing")}, {(known.IsLifted ? "lifted" : "a closure")}, "
      + (known.Effects is { } effects ? IrEffects.Describe(effects) : "unclassified");

  /// <summary>
  /// Checks again the functions a pass changed or made, all in one run of the verifier; the others are
  /// as the verifier last accepted them (#157). Only when it rejects them is each checked on its own, so
  /// that the failure names its function.
  /// </summary>
  /// <exception cref="PassVerificationException">The verifier rejects a function the pass changed.</exception>
  /// <summary>
  /// The verdicts on what a pass changed (#2240): every function it changed and that was there before it, against
  /// what it was. A function the pass made or removed has nothing to be compared with.
  /// </summary>
  private static IEnumerable<RewriteValidation> Validate(IRewriteValidator validator, IIrPass pass, IReadOnlyList<IrFunction> before, IrModule after, OptimizerOptions options) {
    var previous = new Dictionary<string, IrFunction>(StringComparer.Ordinal);
    foreach (var function in before)
      previous.TryAdd(function.Name, function);

    return [.. after.Functions
      .Where(function => previous.TryGetValue(function.Name, out var old) && !ReferenceEquals(old, function))
      .SelectMany(function => validator.Validate(pass.Id, previous[function.Name], function, options.Facts.ContainsKey(function.Name)))];
  }

  private static void Verify(IIrPass pass, IReadOnlyList<IrFunction> before, IrModule after) {
    var unchanged = new HashSet<IrFunction>(before, ReferenceEqualityComparer.Instance);
    var changed = after.Functions.Where(function => !unchanged.Contains(function)).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    if (changed.Count == 0 || IrVerifier.Verify(after, changed).Count == 0)
      return;

    foreach (var function in after.Functions.Where(function => changed.Contains(function.Name)))
      if (IrVerifier.Verify(after, new HashSet<string>(StringComparer.Ordinal) { function.Name }) is { Count: > 0 } problems)
        throw new PassVerificationException(pass.Id, function.Name, [.. problems.Select(problem => problem.Message)]);
  }

  /// <summary>
  /// The functions the next round looks at: those a round changed, and those that call one of them,
  /// whose inlining may now go differently. A function the passes left as it was they leave so again.
  /// </summary>
  private static HashSet<string> Dirty(IReadOnlyList<IrFunction> before, IReadOnlyList<IrFunction> after) {
    var unchanged = new HashSet<IrFunction>(before, ReferenceEqualityComparer.Instance);
    var changed = after.Where(function => !unchanged.Contains(function)).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    var dirty = new HashSet<string>(changed, StringComparer.Ordinal);
    foreach (var function in after)
      if (!dirty.Contains(function.Name) && IrPassSupport.Nodes(function.Body).OfType<IrCall>().Any(call => changed.Contains(call.Function)))
        dirty.Add(function.Name);

    return dirty;
  }

}
