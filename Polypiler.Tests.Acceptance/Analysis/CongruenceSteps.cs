using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Congruence;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Analysis;

/// <summary>The steps of <c>tests/features/intrinsics/ana-congruence.feature</c>: congruences of the variables of C# methods imported into the IR.</summary>
[Binding, Scope(Feature = "Congruence analysis")]
public sealed class CongruenceSteps {

  private IrFunction? _function;
  private ValueFacts? _facts;
  private Truth[] _answers = [];

  private ProgramPoint BeforeReturn => new(this._function!.Body, this._function.Body.Statements.Count - 1);

  private IrLocal Local(string name) => this._function!.Parameters.Concat(this._function.Locals).First(local => local.Name == name);

  private Core.Analysis.Congruence.Congruence Fact(string name) => this._facts!.CongruenceAt(new IrLocalRef(this.Local(name)), this.BeforeReturn);

  [Given("^the analysed C# method \"(.*)\"$")]
  public void Method(string method) => this._function = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(method)).Functions[0];

  [When("^the congruence analysis runs$")]
  public void Runs() => this._facts = new ValueFacts(this._function!).Add(new CongruenceAnalysis(this._function!));

  [Then("^\"(.*)\" is congruent to (\\d+) modulo (\\d+)$")]
  public void Congruent(string name, int residue, int modulus) {
    var fact = this.Fact(name);
    Assert.That((fact.Residue, fact.Modulus), Is.EqualTo(((BigInteger)residue, (BigInteger)modulus)), fact.ToString());
  }

  [Then("^\"(.*)\" is the constant (\\d+)$")]
  public void Constant(string name, int value) => Assert.That(this.Fact(name), Is.EqualTo(Core.Analysis.Congruence.Congruence.Constant(value)));

  [Then("^the congruence fact of \"(.*)\" is Unknown$")]
  public void Unknown(string name) => Assert.That(this.Fact(name).IsUnknown, Is.True);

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

}
