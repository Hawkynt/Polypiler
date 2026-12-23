using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>
/// The steps of <c>tests/features/optimize/opt-dataflow-stage.feature</c> (#2212): a C# loop translated to C#
/// with and without the DataFlow stage, the notes of <c>--explain-opt</c>, what the outputs compute,
/// compiled by Roslyn, against the source compiled by Roslyn, and the stage run in process on the imported
/// module.
/// </summary>
[Binding, Scope(Feature = "The DataFlow stage")]
public sealed class DataFlowStageSteps(PrototypeScenario scenario) {

  /// <summary>A loop that carries <c>s</c>, which nothing reads after its update.</summary>
  private const string Loop = "public static int Count(int n) { int s = 0; int i = 0; while (i < n) { s = s + i; i = i + 1; } return i; }";

  /// <summary>A function without a loop, so without a block.</summary>
  private const string Straight = "public static int Plain(int a, int b) => a * b + 1;";

  private static readonly int[] _arguments = [-1, 0, 1, 7, 100];

  private string _function = "";
  private (string Path, string Text) _generated;
  private string _notes = "";
  private OptimizationResult? _result;
  private IrModule? _module;

  private IrModule Imported => PrototypeFixture.Import(scenario.Source, File.ReadAllText(scenario.Workspace.Resolve(scenario.Source)));

  private IrFunction Function(IrModule module) => module.Functions.Single(function => function.Name.EndsWith(this._function, StringComparison.Ordinal));

  private static byte[] Bytes(IrFunction function) => IrModuleFormat.Write(new IrModule("m", [function]));

  /// <summary>Translates the source to C# for net10.0 with further options, keeping the notes the command wrote.</summary>
  private (string Path, string Text) Translate(params string[] further) {
    var output = "out-" + Guid.NewGuid().ToString("N");
    var result = scenario.Polypiler.Run(["translate", scenario.Source, "--from", "csharp", "--to", "csharp", "--output", output, "--profile", "net10.0", .. further]);
    Assert.That(result.ExitCode, Is.Zero, result.Output);
    this._notes = result.Output;
    var file = Directory.GetFiles(scenario.Workspace.Resolve(output)).Single(path => Path.GetFileName(path) != "polypiler.manifest.json");
    return (file, File.ReadAllText(file));
  }

  [Given("^a C# loop carrying a local that is never read after its update$")]
  [Given("^the same loop$")]
  public void ALoop() {
    scenario.Snippet(Loop);
    this._function = "Count";
  }

  [Given("^a function without loops$")]
  public void AStraightFunction() {
    scenario.Snippet(Loop + " " + Straight);
    this._function = "Plain";
  }

  [When("^it is translated with --opt default --explain-opt$")]
  public void TranslatedWithRemarks() => this._generated = this.Translate("--opt", "default", "--explain-opt");

  /// <summary>Translates with the pass disabled, with its notes, and runs the optimizer in process with it disabled.</summary>
  [When("^it is translated with --disable-opt O0603$")]
  public void TranslatedWithoutThePass() {
    this._generated = this.Translate("--disable-opt", "O0603", "--explain-opt");
    this._module = this.Imported;
    this._result = Optimizer.Run(this._module, new OptimizerOptions { Verify = true, KeepAlternatives = true, Disabled = new HashSet<string> { "O0603" } });
  }

  [When("^the DataFlow stage runs$")]
  public void StageRuns() {
    this._module = this.Imported;
    this._result = Optimizer.Run(this._module, new OptimizerOptions { Verify = true, KeepAlternatives = true, Rules = new RuleTable([]) });
  }

  [Then("^the remarks list \"(O\\d{4})\" as applied$")]
  public void Applied(string id) => Assert.That(this._notes, Does.Contain($"opt {id} dead block-parameter removal: '"), this._notes);

  [Then("^the output returns the same values as with --opt none$")]
  public void SameAsNone() {
    var plain = this.Translate("--opt", "none");
    var source = GeneratedCSharp.CompileSource(File.ReadAllText(scenario.Workspace.Resolve(scenario.Source)));
    var optimized = GeneratedCSharp.Compile(this._generated.Text, false);
    var unoptimized = GeneratedCSharp.Compile(plain.Text, false);
    foreach (var argument in _arguments) {
      var call = new PrototypeCall(this._function, [argument]);
      Assert.That(optimized.Outcome(call), Is.EqualTo(unoptimized.Outcome(call)), $"{call.Method}({argument})\n{this._generated.Text}");
      Assert.That(optimized.Outcome(call), Is.EqualTo(source.Outcome(call)), $"{call.Method}({argument})");
    }
  }

  /// <summary>The function the stage left alone is the tree the rules left, byte for byte, and was never converted; the loop beside it was.</summary>
  [Then("^its IR text is identical before and after the stage$")]
  public void Identical() {
    var function = this.Function(this._module!);
    Assert.That(Bytes(this.Function(this._result!.Module)), Is.EqualTo(Bytes(function)));
    Assert.That(this._result.Converted, Does.Not.Contain(function.Name));
    Assert.That(this._result.Converted, Has.Some.EndsWith("Count"));
  }

  [Then("^no DataFlow conversion happens for it$")]
  public void NotConverted() {
    Assert.That(this._result!.Converted, Is.Empty);
    Assert.That(this._result.Applications.Select(application => application.Id), Has.None.EqualTo("O0603"));
    Assert.That(this._notes, Does.Not.Contain("O0603"), this._notes);
  }

}
