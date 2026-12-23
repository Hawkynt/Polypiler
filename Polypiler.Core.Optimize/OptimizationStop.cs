namespace Polypiler.Core.Optimize;

/// <summary>
/// A stage of the optimizer that ended before its fixed point (#157): at its cap with a change in its
/// last iteration, or for one function over its budget. Either way the IR is valid, as every rewrite
/// leaves it valid, and <c>translate</c> goes on with a warning.
/// </summary>
/// <param name="Stage">The stage: <see cref="RulesStage"/>, <see cref="DataFlowStage"/>, <see cref="ModulePassesStage"/> or <see cref="SaturationStage"/>.</param>
/// <param name="Iterations">The iterations the stage ran when it reached its cap; 0 for a function over its budget.</param>
/// <param name="Function">The function over its budget, or <see langword="null"/> for the cap of the stage.</param>
public sealed record OptimizationStop(string Stage, int Iterations, string? Function) {

  /// <summary>The rule fixpoint of the optimizer.</summary>
  public const string RulesStage = "rules";

  /// <summary>The passes over DIR (#2212).</summary>
  public const string DataFlowStage = "dataflow";

  /// <summary>The passes over the legalized module.</summary>
  public const string ModulePassesStage = "module passes";

  /// <summary>Equality saturation (O0602): a region of the function stopped at a limit and kept the cheapest form found by then.</summary>
  public const string SaturationStage = "saturation";

  /// <summary><c>PLY0352</c>: a stage ended before its fixed point. Argument: the stop.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Descriptor = new("PLY0352", DiagnosticSeverity.Warning, null, "{0}", "optimize.fixed-point");

  /// <summary>A stage that reached its cap with a change in its last iteration.</summary>
  /// <param name="stage">The stage.</param>
  /// <param name="iterations">Its cap.</param>
  /// <returns>The stop.</returns>
  public static OptimizationStop Cap(string stage, int iterations) => new(stage, iterations, null);

  /// <summary>A function that a stage left as it is, as it went over its budget.</summary>
  /// <param name="stage">The stage.</param>
  /// <param name="function">The function.</param>
  /// <returns>The stop.</returns>
  public static OptimizationStop Budget(string stage, string function) => new(stage, 0, function);

  /// <summary>The stop as the warning says it.</summary>
  public override string ToString() => this.Function is null
    ? $"stage '{this.Stage}' stopped after {this.Iterations} iterations without reaching a fixed point"
    : this.Stage == SaturationStage
    ? $"function '{this.Function}' exceeded its optimization budget in stage '{this.Stage}'; its regions keep the cheapest form found so far"
    : $"function '{this.Function}' exceeded its optimization budget in stage '{this.Stage}'; it is left as it is";

}
