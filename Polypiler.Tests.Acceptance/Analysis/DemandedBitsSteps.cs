using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Demanded;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Analysis;

/// <summary>The steps of <c>tests/features/intrinsics/ana-demanded.feature</c>: demanded bits of the variables of C# methods imported into the IR.</summary>
[Binding, Scope(Feature = "Demanded-bits analysis")]
public sealed class DemandedBitsSteps {

  private IrModule? _module;
  private IrFunction? _function;
  private ValueFacts? _facts;
  private List<object?> _results = [];

  private IrLocal Local(string name) => this._function!.Parameters.Concat(this._function.Locals).First(local => local.Name == name);

  [Given("^the analysed C# method \"(.*)\"$")]
  public void Method(string method) {
    this._module = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(method));
    this._function = this._module.Functions[0];
  }

  [When("^the demanded-bits analysis runs$")]
  public void Runs() => this._facts = new ValueFacts(this._function!).Add(new DemandedBitsAnalysis(this._function!));

  [Then("^the demanded mask of \"(.*)\" is 0x([0-9A-F]+)$")]
  public void Mask(string name, string hex) {
    var local = this.Local(name);
    var fact = this._facts!.DemandedBitsOf(new IrLocalRef(local));
    var mask = fact.Mask.Sign < 0 ? DemandedBits.Full(DemandedBitsAnalysis.WidthOf(local.Type)) : fact.Mask;
    Assert.That(mask, Is.EqualTo(BigInteger.Parse("0" + hex, System.Globalization.NumberStyles.HexNumber)), fact.ToString());
  }

  [When("^it is executed with y = (\\d+) and every x whose low byte is 0x([0-9A-F]{2}) and whose other bytes are each (.*)$")]
  public void Executed(uint y, string low, string bytes) {
    var choices = bytes.Replace(" or ", ", ").Split(", ").Select(text => System.Convert.ToUInt32(text, 16)).ToList();
    var lowByte = System.Convert.ToUInt32(low, 16);
    this._results = [.. from b1 in choices from b2 in choices from b3 in choices
      select IrInterpreter.Call(this._module!, this._function!.Name, [(b3 << 24) | (b2 << 16) | (b1 << 8) | lowByte, y])];
  }

  [Then("^the result is 0x([0-9A-F]+) in every execution$")]
  public void Result(string hex) {
    var expected = System.Convert.ToInt64(hex, 16);
    Assert.That(this._results, Has.Count.EqualTo(125));
    Assert.That(this._results.Select(result => System.Convert.ToInt64(result)), Is.All.EqualTo(expected));
  }

}
