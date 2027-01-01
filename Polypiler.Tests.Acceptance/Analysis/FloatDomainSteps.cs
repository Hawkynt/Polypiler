using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.FloatDomain;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Analysis;

/// <summary>The steps of <c>tests/features/intrinsics/ana-floatdomain.feature</c>: float facts of the variables of C# methods imported into the IR.</summary>
[Binding, Scope(Feature = "Floating-point domain")]
public sealed class FloatDomainSteps {

  private IrFunction? _function;
  private ValueFacts? _facts;
  private Truth[] _answers = [];

  private IrLocal Local(string name) => this._function!.Parameters.Concat(this._function.Locals).First(local => local.Name == name);

  private ValueFacts Facts => this._facts ??= new ValueFacts(this._function!).Add(new FloatDomainAnalysis(this._function!));

  /// <summary>The point in front of the first return of the body.</summary>
  private ProgramPoint BeforeReturn {
    get {
      var body = this._function!.Body;
      return new(body, Enumerable.Range(0, body.Statements.Count).First(index => body.Statements[index] is IrReturn));
    }
  }

  private FloatFact Fact(string name) => this.Facts.FloatAt(new IrLocalRef(this.Local(name)), this.BeforeReturn);

  /// <summary>The statement that gives a variable its value, with the point in front of it.</summary>
  private (IrExpr Value, ProgramPoint Point) Assignment(string name) {
    (IrExpr, ProgramPoint)? found = null;
    void Walk(IrBlock block) {
      for (var index = 0; index < block.Statements.Count; ++index) {
        var statement = block.Statements[index];
        if (statement is IrDeclare { Initializer: { } value } declare && declare.Local.Name == name)
          found = (value, new ProgramPoint(block, index));

        foreach (var inner in IrTree.Blocks(statement))
          if (!ReferenceEquals(inner, statement))
            Walk(inner);
          else
            Walk((IrBlock)statement);
      }
    }

    Walk(this._function!.Body);
    return found!.Value;
  }

  [Given("^the analysed C# method \"(.*)\"$")]
  public void Method(string method) => this._function = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(method)).Functions[0];

  [When("^the float-domain analysis runs$")]
  public void Runs() => _ = this.Facts;

  [Then("^for \"(.*)\": can be NaN is (true|false), can be negative zero is (true|false), can be negative is (true|false)$")]
  public void Classes(string name, bool nan, bool negativeZero, bool negative) {
    var fact = this.Fact(name);
    Assert.That((fact.CanBeNaN, fact.CanBeNegativeZero, fact.CanBeNegative), Is.EqualTo((nan, negativeZero, negative)), fact.ToString());
  }

  [Then("^the interval of \"(.*)\" is \\[(-?\\d+), (-?\\d+)\\] and \"(.*)\" is integral$")]
  public void Interval(string name, double min, double max, string same) {
    var fact = this.Fact(name);
    Assert.That((fact.Min, fact.Max, fact.Integral, fact.IsFinite, same), Is.EqualTo(((double?)min, (double?)max, true, true, name)), fact.ToString());
  }

  [Then("^Decide for \"(.*)\" <= (-?\\d+\\.\\d+) is (True|False|Unknown)$")]
  public void DecideAtMost(string name, double bound, Truth expected) {
    var local = this.Local(name);
    var comparison = new IrBinary(IrBinaryOp.LessOrEqual, new IrLocalRef(local), new IrConst(local.Type, IrOperators.Bits(local.Type, bound)));
    Assert.That(this.Facts.Decide(comparison, this.BeforeReturn), Is.EqualTo(expected));
  }

  [Then("^Decide for IsNaN of \"(.*)\" is (True|False|Unknown)$")]
  public void DecideIsNaN(string name, Truth expected)
    => Assert.That(this.Facts.Decide(new IrIntrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, [new IrLocalRef(this.Local(name))]), this.BeforeReturn), Is.EqualTo(expected));

  [Then("^Decide for \"(.*)\" == \"(.*)\" is (True|False|Unknown)$")]
  public void DecideEqual(string left, string right, Truth expected)
    => Assert.That(this.Facts.Decide(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(this.Local(left)), new IrLocalRef(this.Local(right))), this.BeforeReturn), Is.EqualTo(expected));

  [When("^Decide is called for the comparisons assigned to \"(.*)\" and to \"(.*)\"$")]
  public void DecideAssigned(string first, string second) {
    var (firstValue, firstPoint) = this.Assignment(first);
    var (secondValue, secondPoint) = this.Assignment(second);
    this._answers = [this.Facts.Decide(firstValue, firstPoint), this.Facts.Decide(secondValue, secondPoint)];
  }

  [Then("^the answers are (True|False|Unknown) and (True|False|Unknown)$")]
  public void Answers(Truth first, Truth second) => Assert.That(this._answers, Is.EqualTo(new[] { first, second }));

  [Then("^the float fact of \"(.*)\" is Unknown$")]
  public void Unknown(string name) => Assert.That(this.Fact(name).IsUnknown, Is.True, this.Fact(name).ToString());

  [Then("^\"(.*)\" can be NaN$")]
  public void CanBeNaN(string name) => Assert.That(this.Fact(name).CanBeNaN, Is.True, this.Fact(name).ToString());

}
