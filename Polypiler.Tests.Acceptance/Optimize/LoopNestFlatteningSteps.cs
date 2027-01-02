using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>
/// The steps of <c>tests/features/optimize/opt-o0623-loop-nest-flattening.feature</c> (#4623) over the functions of
/// <c>tests/fixtures/optimize/o0623</c>, for a target on which one loop is cheaper than a nest.
/// </summary>
[Binding, Scope(Feature = "O0623 run a nest over consecutive elements as one loop")]
public sealed class LoopNestFlatteningSteps {

  private IrModule _before = null!;
  private OptimizationResult _after = null!;

  [Given(@"^a nest that sets p\[y \* w \+ x\] = 0 for a height of (\d+) and a width of (\d+)$")]
  public void Known(string height, string width) => this._before = Import("int[] p", height, width);

  [Given("^the same nest with a 32-bit counter and unknown height and width$")]
  public void Unknown() => this._before = Import("int[] p, int h, int w", "h", "w");

  private static IrModule Import(string parameters, string height, string width) => PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap(
    $"public static void F({parameters}) {{ for (var y = 0; y < {height}; y++) for (var x = 0; x < {width}; x++) p[y * {width} + x] = 0; }}"));

  [When("^it is optimized with only O0623 enabled$")]
  public void Only() => this.Optimize(RuleTable.Default.Ids.ToHashSet());

  [When("^it is optimized with O0623 disabled$")]
  public void Without() => this.Optimize(["O0623"]);

  private void Optimize(HashSet<string> disabled) => this._after = Optimizer.Run(this._before, new OptimizerOptions {
    Target = RuleTarget.Neutral with { FlatLoopNests = true }, Verify = true, Disabled = disabled
  });

  private static int Loops(IrModule module) => module.Functions.Sum(function => IrBodies.Statements(function.Body).Count(statement => statement is IrFor or IrWhile));

  [Then(@"^one loop runs over (\d+) elements and contains no multiplication$")]
  public void IsFlat(int count) {
    Assert.That(Loops(this._after.Module), Is.EqualTo(1));
    Assert.That(IrTree.Nodes(this._after.Module.Functions.Single().Body).OfType<IrBinary>().Select(binary => binary.Op), Has.None.EqualTo(IrBinaryOp.Multiply));
    var elements = Enumerable.Repeat(7, count + 1).ToArray();
    IrInterpreter.Call(this._after.Module, "F", [elements]);
    Assert.That(elements.Count(element => element == 0), Is.EqualTo(count));
    Assert.That(elements[^1], Is.EqualTo(7));
  }

  [Then("^the nest is unchanged and the report says \"(.*)\"$")]
  public void Stays(string reason) {
    this.Unchanged();
    Assert.That(this._after.Remarks.Single().ToString(), Does.StartWith("O0623 refused").And.EndWith(reason));
  }

  [Then("^the nest is unchanged and the report is empty$")]
  public void StaysSilently() {
    this.Unchanged();
    Assert.That(this._after.Remarks.Where(remark => remark.Rule == "O0623"), Is.Empty);
  }

  private void Unchanged() {
    Assert.That(Loops(this._after.Module), Is.EqualTo(2));
    Assert.That(this._after.Applications, Is.Empty);
  }

}
