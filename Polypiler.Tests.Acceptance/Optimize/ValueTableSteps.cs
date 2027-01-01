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
/// The steps of <c>tests/features/optimize/opt-o0630-switch-to-value-table.feature</c> (#4609) over the
/// functions of <c>tests/fixtures/optimize/o0630</c>, for a target that says a table is cheaper than a switch.
/// </summary>
[Binding, Scope(Feature = "O0630 replace a switch that only chooses a constant by a table of the constants")]
public sealed class ValueTableSteps {

  private IrModule _before = null!;
  private OptimizationResult _after = null!;

  [Given("^a switch over month 1 to 12 that returns 31, 28, 31, 30 and so on, and 0 otherwise$")]
  public void Days() => this._before = Import("");

  [Given("^the same switch with a call of Log in one arm$")]
  public void WithAnEffect() => this._before = Import("Log(); ");

  private static IrModule Import(string effect) => PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap(
    "static int logged; static void Log() { logged++; } public static int F(int m) { switch (m) { case 1: case 3: case 5: case 7: case 8: case 10: case 12: return 31; "
    + $"case 2: {effect}return 28; case 4: case 6: case 9: case 11: return 30; default: return 0; }} }}"));

  [When("^it is optimized with only O0630 enabled$")]
  public void Only() => this.Optimize(RuleTable.Default.Ids.ToHashSet());

  [When("^it is optimized with O0630 disabled$")]
  public void Without() => this.Optimize(["O0630"]);

  private void Optimize(HashSet<string> disabled) => this._after = Optimizer.Run(this._before, new OptimizerOptions {
    Target = RuleTarget.Neutral with { ValueTables = true }, Verify = true, Disabled = disabled
  });

  [Then(@"^the function has one table of (\d+) bytes and no switch$")]
  public void Table(int size) {
    var table = this._after.Module.Constants.Single();
    Assert.That((table.Type, table.Values.Count), Is.EqualTo((IrType.Array(IrType.U8), size)));
    Assert.That(Switches(this._after.Module), Is.Empty);
    Assert.That(IrVerifier.Verify(this._after.Module), Is.Empty);
  }

  [Then(@"^(\d+), (\d+), (\d+) and (\d+) give (\d+), (\d+), (\d+) and (\d+)$")]
  public void Give(int first, int second, int third, int fourth, int a, int b, int c, int d) {
    foreach (var module in new[] { this._before, this._after.Module })
      Assert.That(new[] { first, second, third, fourth }.Select(month => IrInterpreter.Call(module, "F", [month])), Is.EqualTo(new object[] { a, b, c, d }));
  }

  [Then("^the switch stays and the report says \"(.*)\"$")]
  public void Stays(string reason) {
    this.Unchanged();
    Assert.That(this._after.Remarks.Single().ToString(), Does.StartWith("O0630 refused (effects): 'F' statement 1").And.Contain(reason));
  }

  [Then("^the switch stays and the report is empty$")]
  public void StaysSilently() {
    this.Unchanged();
    Assert.That(this._after.Remarks.Where(remark => remark.Rule == "O0630"), Is.Empty);
  }

  private void Unchanged() {
    Assert.That(Switches(this._after.Module), Has.Exactly(1).Items);
    Assert.That(this._after.Applications, Is.Empty);
  }

  private static IEnumerable<IrSwitch> Switches(IrModule module) => module.Functions.SelectMany(function => IrBodies.Statements(function.Body)).OfType<IrSwitch>();

}
