using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>
/// The steps of <c>tests/features/optimize/opt-o0648-reserve-known-size.feature</c> (#4648) over the functions of
/// <c>tests/fixtures/optimize/o0648</c>, for a target whose lists are made with a capacity.
/// </summary>
[Binding, Scope(Feature = "O0648 give a growing sequence its final size when the number of elements is known")]
public sealed class ReserveKnownSizeSteps {

  private IrModule _before = null!;
  private OptimizationResult _after = null!;

  [Given(@"^a C# loop that adds i \* i for i below n to a new list$")]
  public void Squares() => this._before = Import("int n", "", "i * i");

  [Given("^a loop bounded by a length read from the input$")]
  public void FromOutside() => this._before = Import("int[] a", "var n = a[0]; ", "a[i + 1]");

  private static IrModule Import(string parameter, string first, string value) => PrototypeFixture.Import("F.cs", "using System.Collections.Generic; " + PrototypeFixture.Wrap(
    $"public static int[] F({parameter}) {{ {first}var l = new List<int>(); for (var i = 0; i < n; i++) l.Add({value}); return l.ToArray(); }}"));

  [When("^it is optimized with only O0648 enabled$")]
  public void Only() => this.Optimize(RuleTable.Default.Ids.ToHashSet());

  [When("^it is optimized with O0648 disabled$")]
  public void Without() => this.Optimize(["O0648"]);

  private void Optimize(HashSet<string> disabled) => this._after = Optimizer.Run(this._before, new OptimizerOptions {
    Target = RuleTarget.Neutral with { ListCapacities = true }, Verify = true, Disabled = disabled
  });

  private IrExpr[] Capacity => [.. this._after.Module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrCollection>().Single(list => list.Op == IrCollectionOp.ListNew).Arguments];

  /// <summary>The capacity a list is made with for a value of <c>n</c>.</summary>
  private object? CapacityFor(int n) {
    var number = IrTree.Nodes(this.Capacity.Single()).OfType<IrLocalRef>().Single().Local;
    return IrInterpreter.Call(new IrModule("M", [new IrFunction("G", true, IrType.I32, [number], [], new IrBlock([new IrReturn(this.Capacity.Single())]))], []), "G", [n]);
  }

  [Then("^the output creates the list with capacity n, and n = 0 gives an empty list$")]
  public void IsReserved() {
    Assert.That(new[] { 0, 1, 7, 100000 }.Select(this.CapacityFor), Is.EqualTo(new object[] { 0, 1, 7, 100000 }));
    Assert.That(IrInterpreter.Call(this._after.Module, "F", [0]), Is.EqualTo(Array.Empty<int>()));
    Assert.That(IrInterpreter.Call(this._after.Module, "F", [4]), Is.EqualTo(new[] { 0, 1, 4, 9 }));
  }

  [Then("^the capacity is at most the cap of the cost model$")]
  public void IsCapped() {
    const int cap = ReserveKnownSize.MaximumFromOutside;
    Assert.That(new[] { -1, 0, cap, cap + 1, int.MaxValue }.Select(this.CapacityFor), Is.EqualTo(new object[] { 0, 0, cap, cap, cap }));
    foreach (var module in new[] { this._before, this._after.Module }) {
      Assert.That(IrInterpreter.Call(module, "F", [new[] { 2, 8, 9 }]), Is.EqualTo(new[] { 8, 9 }));
      Assert.That(() => IrInterpreter.Call(module, "F", [new[] { int.MaxValue, 8, 9 }]), Throws.Exception);
    }
  }

  [Then("^the list is made without a capacity and the report is empty$")]
  public void Stays() {
    Assert.That(this.Capacity, Is.Empty);
    Assert.That(this._after.Applications, Is.Empty);
    Assert.That(this._after.Remarks.Where(remark => remark.Rule == "O0648"), Is.Empty);
  }

}
