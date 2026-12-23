using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// The controlled fixed point of the optimizer stages (#157, step 1): a stage that stops at its cap
/// with a change in its last iteration says so, and a function over its work-unit budget is left as
/// it is for the rest of the stage.
/// </summary>
[TestFixture]
public sealed class ControlledFixedPointTests {

  private static readonly IrLocal _x = new("x", IrType.I32);
  private static readonly IrLocal _p = new("p", IrType.I32);

  private static IrExpr X => new IrLocalRef(_x);

  private static IrExpr Wrapped(IrExpr expression, int times) {
    for (var count = 0; count < times; ++count)
      expression = new IrConvert(IrType.I32, expression);

    return expression;
  }

  private static IrFunction Function(string name, IrExpr result) => new(name, true, IrType.I32, [_x], [], new IrBlock([new IrReturn(result)]));

  private static IrModule Module(params IrFunction[] functions) => new("M", functions);

  /// <summary>Wraps every <c>i32</c> expression in a conversion to <c>i32</c>: it always applies.</summary>
  private sealed class Wrapping() : IrRule("O9001", "wrap every int") {

    public override bool TryApply(IrExpr expression, RuleContext context, [NotNullWhen(true)] out IrExpr? replacement) {
      replacement = expression.Type == IrType.I32 ? new IrConvert(IrType.I32, expression) : null;
      return replacement is not null;
    }

  }

  /// <summary>Takes away one conversion of an <c>i32</c> to <c>i32</c>: what <see cref="Wrapping"/> puts there.</summary>
  private sealed class Unwrapping() : IrRule("O9005", "unwrap an int") {

    public override bool TryApply(IrExpr expression, RuleContext context, [NotNullWhen(true)] out IrExpr? replacement) {
      replacement = expression is IrConvert { Type.Kind: IrTypeKind.I32, Operand.Type.Kind: IrTypeKind.I32 } conversion ? conversion.Operand : null;
      return replacement is not null;
    }

  }

  private static OptimizationResult Rules(IrModule module, OptimizationBudget? budget = null, params IrRule[] rules)
    => Optimizer.Run(module, new OptimizerOptions { Rules = new RuleTable(rules), Verify = true, Budget = budget ?? OptimizationBudget.Default });

  /// <summary>Test design 1: a stage that reaches its fixed point reports nothing.</summary>
  [Test]
  public void RulesReachingTheirFixedPoint_ReportNoStop() {
    var result = Rules(Module(Function("F", Wrapped(X, 2))), null, new Unwrapping());
    Assert.That(result.Applications, Has.Count.EqualTo(2));
    Assert.That(result.Stops, Is.Empty);
    Assert.That(IrText.Of(result.Module), Is.EqualTo(IrText.Of(Module(Function("F", X)))));
  }

  /// <summary>Test design 2 and 3: a change in the iterations up to the seventh is no stop, a change in the eighth is.</summary>
  [TestCase(7, false)]
  [TestCase(8, true)]
  public void RulesChangingUpToTheCap_StopOnlyWithAChangeInTheLastIteration(int conversions, bool stopped) {
    var result = Rules(Module(Function("F", Wrapped(X, conversions))), null, new Unwrapping());
    Assert.That(result.Applications, Has.Count.EqualTo(conversions));
    Assert.That(result.Stops, stopped ? Is.EqualTo(new[] { OptimizationStop.Cap(OptimizationStop.RulesStage, OptimizerOptions.DefaultPassLimit) }) : Is.Empty);
  }

  /// <summary>Two rules undoing each other run to the cap; what they leave is valid IR.</summary>
  [Test]
  public void RulesUndoingEachOther_StopAtTheCapWithAWarning() {
    var result = Rules(Module(Function("F", X)), null, new Unwrapping(), new Wrapping());
    Assert.That(result.Applications, Has.Count.EqualTo(OptimizerOptions.DefaultPassLimit));
    Assert.That(result.Stops.Select(stop => stop.ToString()), Is.EqualTo(new[] { "stage 'rules' stopped after 8 iterations without reaching a fixed point" }));
    Assert.That(IrVerifier.Verify(result.Module), Is.Empty);
  }

  /// <summary>Test design 5 and 6: a pass over a function costs two units here; the budget is checked before each pass, and the pass that crosses it completes.</summary>
  [TestCase(14, 8, false)]
  [TestCase(13, 7, true)]
  public void RulesOverTheBudget_LeaveTheFunctionAlone(long units, int applications, bool overBudget) {
    var result = Rules(Module(Function("F", X)), new OptimizationBudget(0, units), new Wrapping());
    Assert.That(result.Applications, Has.Count.EqualTo(applications));
    Assert.That(result.Stops, Is.EqualTo(overBudget
      ? new[] { OptimizationStop.Budget(OptimizationStop.RulesStage, "F") }
      : new[] { OptimizationStop.Cap(OptimizationStop.RulesStage, OptimizerOptions.DefaultPassLimit) }));
  }

  /// <summary>Test design 7: the budget of one function leaves the others to run on; it grows with the size of the function.</summary>
  [Test]
  public void RulesOverTheBudgetOfOneFunction_RunOnTheOthers() {
    var sum = Enumerable.Repeat(X, 7).Aggregate((left, right) => new IrBinary(IrBinaryOp.Add, left, right));
    var result = Rules(Module(Function("F", X), Function("G", sum)), new OptimizationBudget(1, 0), new Wrapping());
    Assert.That(result.Applications.Count(application => application.Function == "F"), Is.EqualTo(2));
    Assert.That(result.Applications.Count(application => application.Function == "G"), Is.EqualTo(OptimizerOptions.DefaultPassLimit));
    Assert.That(result.Stops.Select(stop => stop.ToString()), Is.EqualTo(new[] {
      "function 'F' exceeded its optimization budget in stage 'rules'; it is left as it is",
      "stage 'rules' stopped after 8 iterations without reaching a fixed point"
    }));
  }

  /// <summary>Test design 8 and 9: no stage at <c>--opt none</c>, nothing to stop in an empty module.</summary>
  [Test]
  public void NothingToRun_ReportsNoStop() {
    Assert.That(Optimizer.Run(Module(Function("F", X)), new OptimizerOptions { Level = OptimizationLevel.None, Rules = new RuleTable([new Wrapping()]) }).Stops, Is.Empty);
    Assert.That(Rules(Module(), null, new Wrapping()).Stops, Is.Empty);
    Assert.That(new IrPassPipeline([new Touching()]).Run(Library(), new OptimizerOptions { Level = OptimizationLevel.None }).Stops, Is.Empty);
  }

  /// <summary>Test design 10: the stops and the module are the same in two runs.</summary>
  [Test]
  public void TwoRuns_StopAlike() {
    var module = Module(Function("F", X), Function("G", Wrapped(X, 3)));
    var first = Rules(module, new OptimizationBudget(1, 0), new Wrapping());
    var second = Rules(module, new OptimizationBudget(1, 0), new Wrapping());
    Assert.That(second.Stops, Is.EqualTo(first.Stops));
    Assert.That(IrText.Of(second.Module), Is.EqualTo(IrText.Of(first.Module)));
  }

  [Test]
  public void TheDefaultBudget_Is64UnitsAnInstructionAnd10000() {
    var function = Function("F", new IrBinary(IrBinaryOp.Add, X, X));
    Assert.That(OptimizationBudget.Default, Is.EqualTo(new OptimizationBudget(64, 10_000)));
    Assert.That(OptimizationBudget.Default.For(function), Is.EqualTo(64 * 4 + 10_000), "one statement and three expression nodes");
  }

  /// <summary>A module of <c>F(x)</c> and the library function <c>H(p)</c> that legalization would have copied in.</summary>
  private static IrModule Library()
    => new("M", [Function("F", X), new IrFunction("H", false, IrType.I32, [_p], [], new IrBlock([new IrReturn(new IrLocalRef(_p))]))]) { Implementations = [("H", "Library")] };

  /// <summary>A pass that looks at <c>H</c> whenever it may and replaces it by a copy of the same size: a change in every round.</summary>
  private sealed class Touching : IIrPass {

    public int Looks { get; private set; }

    public string Id => "O9997";

    public string Name => "touching";

    public IrModule Run(IrModule module, Func<IrFunction, bool> scope, Action<string, string> applied) {
      var helper = module.Functions.Single(function => function.Name == "H");
      if (!scope(helper))
        return module;

      ++this.Looks;
      applied("H", "1");
      return module with { Functions = [.. module.Functions.Select(function => function == helper ? helper with { Body = new IrBlock(helper.Body.Statements) } : function)] };
    }

  }

  /// <summary>Test design 4: the module passes stop at their round limit with a warning.</summary>
  [Test]
  public void ModulePassesChangingInEveryRound_StopAtTheRoundLimit() {
    var touching = new Touching();
    var result = new IrPassPipeline([touching]).Run(Library(), new OptimizerOptions { Verify = true });
    Assert.That(touching.Looks, Is.EqualTo(IrPassPipeline.RoundLimit));
    Assert.That(result.Stops.Select(stop => stop.ToString()), Is.EqualTo(new[] { "stage 'module passes' stopped after 6 iterations without reaching a fixed point" }));
  }

  /// <summary>
  /// Test design 5 and 6 for the module passes: a look at <c>H</c> costs its size, two units; a pass
  /// looks at a function only while the look fits in what is left of its budget.
  /// </summary>
  [TestCase(4, 2, true)]
  [TestCase(3, 1, true)]
  [TestCase(12, 6, false)]
  public void ModulePassesOverTheBudget_LeaveTheFunctionAlone(long units, int looks, bool overBudget) {
    var touching = new Touching();
    var result = new IrPassPipeline([touching]).Run(Library(), new OptimizerOptions { Verify = true, Budget = new OptimizationBudget(0, units) });
    Assert.That(touching.Looks, Is.EqualTo(looks));
    Assert.That(result.Stops, Is.EqualTo(overBudget
      ? new[] { OptimizationStop.Budget(OptimizationStop.ModulePassesStage, "H") }
      : new[] { OptimizationStop.Cap(OptimizationStop.ModulePassesStage, IrPassPipeline.RoundLimit) }));
  }

  /// <summary>Test design 11: <c>translate</c> reports each stop as the warning <c>PLY0352</c>.</summary>
  [Test]
  public void TranslateReportsAStop_AsAWarning() {
    using var output = new StringWriter();
    using var error = new StringWriter();
    var context = new CliContext(output, error, "", DiagnosticsFormat.Text, false, Directory.GetCurrentDirectory());
    var result = new OptimizationResult(Module(), []) {
      Stops = [OptimizationStop.Budget(OptimizationStop.RulesStage, "F"), OptimizationStop.Cap(OptimizationStop.RulesStage, 8)]
    };
    TranslateCommand.ReportStops(result, context);
    Assert.That(error.ToString().TrimEnd().Split(Environment.NewLine), Is.EqualTo(new[] {
      "polypiler: warning PLY0352: function 'F' exceeded its optimization budget in stage 'rules'; it is left as it is",
      "polypiler: warning PLY0352: stage 'rules' stopped after 8 iterations without reaching a fixed point"
    }));
  }

}
