using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.DataFlow;
using Polypiler.Core.DataFlow.Verification;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.DataFlow;

/// <summary>
/// The <see cref="PassStage.DataFlow"/> stage (#2212), between the rules and legalization: every function some
/// enabled <see cref="IDirPass"/> wants is converted to DIR, the passes that want it run in order, and a function
/// a pass changed is structured back into the tree. A function no pass changed keeps its tree as it was.
/// <list type="bullet">
/// <item>A function that holds an alternative (ADR 0400) or a block value is left alone: legalization still
/// chooses a part of each alternative, which DIR does not keep, and the rules do not look into block values.</item>
/// <item>A pass costs the units it reports, and at least one per value and block of the function; a pass that
/// would take the function over the budget of the stage does not run, and the function keeps its tree with
/// <c>PLY0352</c>.</item>
/// <item>With <see cref="OptimizerOptions.Verify"/>, the DIR a pass changed is checked by <see cref="DirVerifier"/>
/// and the tree it structures back by <see cref="IrVerifier"/>; a failure is <c>PLY0353</c>.</item>
/// </list>
/// </summary>
internal static class DataFlowStage {

  /// <summary>The passes of the stage, in the order they run.</summary>
  public static IReadOnlyList<IDirPass> DefaultPasses { get; } = [new O0603DeadBlockParameterRemoval()];

  public static void Run(IrModule module, List<IrFunction> functions, OptimizerOptions options, List<RuleApplication> applications,
    Action<RewriteRemark> remark, List<OptimizationStop> stops, List<string> converted) {
    var passes = options.DirPasses.Where(pass => !options.Disabled.Contains(pass.Id)).ToList();
    if (passes.Count == 0)
      return;

    for (var index = 0; index < functions.Count; ++index) {
      var function = functions[index];
      if (IrAlternatives.Holds(function) || IrBlockValues.Holds(function))
        continue;

      var wanting = passes.Where(pass => pass.Wants(function)).ToList();
      if (wanting.Count == 0)
        continue;

      var current = module with { Functions = functions };
      if (TreeToDir.Convert(current, function, []) is not { } dir)
        continue;

      converted.Add(function.Name);
      if (Optimize(current, function, dir, wanting, options, stops) is not { } changes)
        continue;

      var structured = DirToTree.Structure(dir, null, module.Constants);
      functions[index] = function with { Parameters = structured.Parameters, Locals = structured.Locals, Body = structured.Body };
      if (options.Verify && IrVerifier.Verify(module with { Functions = functions }, new HashSet<string>(StringComparer.Ordinal) { function.Name }) is { Count: > 0 } problems)
        throw new PassVerificationException(changes[0].Pass.Id, function.Name, [.. problems.Select(problem => problem.Message)]);

      foreach (var (pass, detail) in changes) {
        applications.Add(new(pass.Id, pass.Name, function.Name, ""));
        remark(new AppliedRemark(pass.Id, new(function.Name, ""), null, detail));
      }
    }
  }

  /// <summary>Runs the passes over the DIR of a function within its budget.</summary>
  /// <returns>The changes, each with its pass, in order; <see langword="null"/> when nothing changed or the budget ran out.</returns>
  private static List<(IDirPass Pass, string Detail)>? Optimize(IrModule module, IrFunction function, DirFunction dir, List<IDirPass> passes, OptimizerOptions options, List<OptimizationStop> stops) {
    var budget = options.Budget.For(function);
    var spent = 0L;
    var changes = new List<(IDirPass, string)>();
    foreach (var pass in passes) {
      var floor = dir.ValueCount + dir.Blocks.Count;
      if (spent + floor > budget) {
        stops.Add(OptimizationStop.Budget(OptimizationStop.DataFlowStage, function.Name));
        return null;
      }

      var context = new DirPassContext(module, function.Name);
      var changed = pass.Run(dir, context);
      spent += Math.Max(floor, context.Units);
      if (!changed)
        continue;

      if (options.Verify && DirVerifier.Verify(dir, DirModuleContext.Of(module)) is { IsValid: false } verification)
        throw new PassVerificationException(pass.Id, function.Name, [.. verification.Diagnostics.Select(diagnostic => diagnostic.Message)]);
      changes.AddRange(context.Applied.Select(detail => (pass, detail)));
      if (context.Applied.Count == 0)
        changes.Add((pass, pass.Name));
    }

    return changes.Count > 0 ? changes : null;
  }

}
