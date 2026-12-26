using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>The steps of <c>tests/features/optimize/opt-wrapping-conversions.feature</c> (#3326): the pass on an imported generator and on a product that traps.</summary>
[Binding, Scope(Feature = "O0062 computes a big integer a conversion cuts in a fixed width")]
public sealed class WrappingConversionSteps {

  private IrModule? _module;

  private IEnumerable<IrExpr> Exact => this._module!.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Where(node => node is IrBinary or IrUnary && node.Type.IsBigInt);

  [Given("^the JavaScript function splitmix that masks each step with 0xFFFFFFFFFFFFFFFFn$")]
  public void TheGenerator() {
    var imported = JavaScriptFrontend.Import("splitmix.mjs", """
      const MASK = 0xFFFFFFFFFFFFFFFFn;
      /** @param {number} count */
      export function splitmix(count) {
        let state = 0x9E3779B97F4A7C15n;
        let sum = 0n;
        for (let i = 0; i < count; ++i) {
          state = (state + 0x9E3779B97F4A7C15n) & MASK;
          let z = state;
          z = ((z ^ (z >> 30n)) * 0xBF58476D1CE4E5B9n) & MASK;
          z = ((z ^ (z >> 27n)) * 0x94D049BB133111EBn) & MASK;
          sum = (sum + (z ^ (z >> 31n))) & MASK;
        }
        return sum;
      }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    this._module = imported.Module;
    Assert.That(this.Exact, Is.Not.Empty, "the frontend leaves the sums to the pass");
  }

  [Given("^a module that converts a \\* b to u64 and traps where it does not fit$")]
  public void TheProduct() {
    var (a, b) = (new IrLocal("a", IrType.BigInt), new IrLocal("b", IrType.BigInt));
    this._module = new("M", [new IrFunction("Product", true, IrType.U64, [a, b], [], new IrBlock([
      new IrReturn(new IrConvert(IrType.U64, new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(a), new IrLocalRef(b)), IrConversion.Trap))
    ]))]);
  }

  [When("^(?:it is imported and )?O0062 runs$")]
  public void ThePassRuns() {
    this._module = PyIntSpecialization.Run(this._module!).Module;
    Assert.That(IrVerifier.Verify(this._module), Is.Empty);
  }

  [Then("^no operation of the function has the type bigint$")]
  public void NothingExact() => Assert.That(this.Exact, Is.Empty);

  [Then("^the product still has the type bigint$")]
  public void TheProductIsExact() => Assert.That(this.Exact.Single(), Is.InstanceOf<IrBinary>().With.Property("Op").EqualTo(IrBinaryOp.Multiply));

  [Then("^splitmix of (\\d+) is (\\d+), the value node 22 gives$")]
  public void Gives(int count, string value)
    => Assert.That(((IFormattable)IrInterpreter.Call(this._module!, "splitmix", [(double)count])!).ToString(null, CultureInfo.InvariantCulture), Is.EqualTo(value));

  [Then("^(\\d+) times (\\d+) traps with \"(.*)\"$")]
  public void Traps(string left, string right, string message)
    => Assert.That(() => IrInterpreter.Call(this._module!, "Product", [BigInteger.Parse(left, CultureInfo.InvariantCulture), BigInteger.Parse(right, CultureInfo.InvariantCulture)]),
      Throws.InstanceOf<IrException>().With.Message.Contains(message));

}
