using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>
/// The steps of <c>tests/features/optimize/opt-o0624-delayed-modular-reduction.feature</c> (#4624) over the functions of
/// <c>tests/fixtures/optimize/o0624</c>, for a target on which a second loop is cheaper than a division in every pass.
/// </summary>
[Binding, Scope(Feature = "O0624 reduce a sum modulo a constant once per block instead of once per step")]
public sealed class DelayedModularReductionSteps {

  private IrModule _before = null!;
  private OptimizationResult _after = null!;

  [Given("^the loop of Adler-32 with 32-bit sums starting at 1 and 0$")]
  public void Adler() => this._before = Import("uint F(byte[] data) { uint a = 1, b = 0; for (var i = 0; i < data.Length; i++) { a = (a + data[i]) % 65521; b = (b + a) % 65521; } return b << 16 | a; }");

  [Given(@"^a loop that writes \(s \+ x\) % 65521 into an array for every step$")]
  public void Visible() => this._before = Import("void F(byte[] data, uint[] o) { uint s = 0; for (var i = 0; i < data.Length; i++) { s = (s + data[i]) % 65521; o[i] = s; } }");

  private static IrModule Import(string function) => PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + function));

  [When("^it is optimized with only O0624 enabled$")]
  public void Only() => this.Optimize(RuleTable.Default.Ids.ToHashSet());

  [When("^it is optimized with O0624 disabled$")]
  public void Without() => this.Optimize([.. RuleTable.Default.Ids, "O0624"]);

  private void Optimize(HashSet<string> disabled) => this._after = Optimizer.Run(this._before, new OptimizerOptions {
    Target = RuleTarget.Neutral with { DelayedReductions = true }, Verify = true, Disabled = disabled
  });

  [Then("^the output reduces after at most (\\d+) bytes, and \"(.*)\" gives 0x([0-9A-F]+)$")]
  public void ReducesInBlocks(string passes, string text, string checksum) {
    Assert.That(this._after.Remarks.Single().ToString(), Does.StartWith("O0624 applied").And.EndWith($"reduced once in {passes} passes"));
    var inner = IrBodies.Statements(this._after.Module.Functions.Single().Body).OfType<IrFor>().Single();
    Assert.That(IrTree.Nodes(inner).OfType<IrBinary>().Select(binary => binary.Op), Has.None.EqualTo(IrBinaryOp.Remainder));
    Assert.That(this.Checksum(Encoding.ASCII.GetBytes(text)), Is.EqualTo(uint.Parse(checksum, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));

    // One byte more in a block would wrap the second sum around.
    var greatest = Enumerable.Repeat((byte)255, 2 * int.Parse(passes, CultureInfo.InvariantCulture) + 1).ToArray();
    Assert.That(this.Checksum(greatest), Is.EqualTo(IrInterpreter.Call(this._before, "F", [greatest])));
  }

  private object? Checksum(byte[] data) => IrInterpreter.Call(this._after.Module, "F", [data]);

  [Then("^the loop is unchanged$")]
  public void Unchanged() {
    Assert.That(IrText.Of(this._after.Module), Is.EqualTo(IrText.Of(this._before)));
    Assert.That(this._after.Applications, Is.Empty);
  }

}
