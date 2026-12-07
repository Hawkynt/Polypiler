using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.KnownBits;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Analysis;

/// <summary>The steps of <c>tests/features/intrinsics/ana-knownbits.feature</c>: known bits of the variables of C# methods imported into the IR.</summary>
[Binding, Scope(Feature = "Known-bits analysis")]
public sealed class KnownBitsSteps {

  private IrFunction? _function;
  private ValueFacts? _facts;
  private Truth[] _answers = [];

  private ProgramPoint BeforeReturn => new(this._function!.Body, this._function.Body.Statements.Count - 1);

  private IrLocal Local(string name) => this._function!.Parameters.Concat(this._function.Locals).First(local => local.Name == name);

  private IrIf Branch => this._function!.Body.Statements.OfType<IrIf>().Single();

  private Core.Analysis.KnownBits.KnownBits Fact(string name, ProgramPoint point) => this._facts!.KnownBitsAt(new IrLocalRef(this.Local(name)), point);

  [Given("^the analysed C# method \"(.*)\"$")]
  public void Method(string method) => this._function = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(method)).Functions[0];

  [When("^the known-bits analysis runs$")]
  public void Runs() => this._facts = new ValueFacts(this._function!).Add(new KnownBitsAnalysis(this._function!));

  [Then("^the known zeros of \"(.*)\" are (0x[0-9A-F]+) and the known ones are (0x[0-9A-F]+)$")]
  public void ZerosAndOnes(string name, string zeros, string ones) {
    var fact = this.Fact(name, this.BeforeReturn);
    Assert.That((KnownBitsDomain.Hex(fact.Zeros, fact.Width), KnownBitsDomain.Hex(fact.Ones, fact.Width)), Is.EqualTo((zeros, ones)), fact.ToString());
  }

  [Then("^the known-bits fact of \"(.*)\" is unknown$")]
  public void Unknown(string name) => Assert.That(this.Fact(name, this.BeforeReturn).IsUnknown, Is.True);

  [When("^Decide is called for \"(.*)\" == (\\d+) and for \"(.*)\" == (\\d+)$")]
  public void Decide(string first, uint firstValue, string second, uint secondValue) {
    this.Runs();
    this._answers = [
      this._facts!.Decide(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(this.Local(first)), new IrConst(IrType.U32, firstValue)), this.BeforeReturn),
      this._facts!.Decide(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(this.Local(second)), new IrConst(IrType.U32, secondValue)), this.BeforeReturn)
    ];
  }

  [Then("^the answers are (True|False|Unknown) and (True|False|Unknown)$")]
  public void Answers(Truth first, Truth second) => Assert.That(this._answers, Is.EqualTo(new[] { first, second }));

  [Then("^the known zeros of \"(.*)\" at the entry of the then branch are (0x[0-9A-F]+)$")]
  public void ThenZeros(string name, string zeros) {
    var fact = this.Fact(name, ProgramPoint.Entry(this.Branch.Then));
    Assert.That(KnownBitsDomain.Hex(fact.Zeros, fact.Width), Is.EqualTo(zeros), fact.ToString());
  }

  [Then("^the known-bits fact of \"(.*)\" at the entry of the else branch is unknown$")]
  public void ElseUnknown(string name) => Assert.That(this.Fact(name, ProgramPoint.Entry(this.Branch.Else!)).IsUnknown, Is.True);

}
