using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Relational;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Analysis;

/// <summary>The steps of <c>tests/features/intrinsics/ana-relational.feature</c>: relations between the variables of C# methods imported into the IR.</summary>
[Binding, Scope(Feature = "Relational bounds")]
public sealed class RelationalSteps {

  private IrFunction? _function;
  private ValueFacts? _facts;
  private Truth _answer;
  private BigInteger? _difference;

  private IrLocal Local(string name) => this._function!.Parameters.Concat(this._function.Locals).First(local => local.Name == name);

  private ValueFacts Facts => this._facts ??= new ValueFacts(this._function!).Add(new RelationalAnalysis(this._function!));

  /// <summary>The last statement that gives a variable its value, with the point in front of it.</summary>
  private (IrExpr Value, ProgramPoint Point) Assignment(string name) {
    (IrExpr, ProgramPoint)? found = null;
    void Walk(IrBlock block) {
      for (var index = 0; index < block.Statements.Count; ++index) {
        var statement = block.Statements[index];
        if (statement is IrDeclare { Initializer: { } value } declare && declare.Local.Name == name || statement is IrAssign assign && assign.Local.Name == name)
          found = (statement is IrDeclare d ? d.Initializer! : ((IrAssign)statement).Value, new ProgramPoint(block, index));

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

  [When("^Decide is called for the comparison assigned to \"(.*)\"$")]
  public void Decide(string name) {
    var (value, point) = this.Assignment(name);
    this._answer = this.Facts.Decide(value, point);
  }

  [Then("^the answer is (True|False|Unknown)$")]
  public void Answer(Truth expected) => Assert.That(this._answer, Is.EqualTo(expected));

  [Then("^MaxDifference\\(\"(.*)\", \"(.*)\"\\) in the unsigned view where \"(.*)\" is assigned is (-?\\d+)$")]
  public void DifferenceWhere(string x, string y, string name, int expected) {
    var (_, point) = this.Assignment(name);
    Assert.That(this.Facts.MaxDifference(new IrLocalRef(this.Local(x)), new IrLocalRef(this.Local(y)), Signedness.Unsigned, point), Is.EqualTo((BigInteger?)expected));
  }

  [When("^MaxDifference\\(\"(.*)\", \"(.*)\"\\) is asked in the unsigned view before the return$")]
  public void DifferenceBeforeReturn(string x, string y) {
    var point = new ProgramPoint(this._function!.Body, this._function.Body.Statements.Count - 1);
    this._difference = this.Facts.MaxDifference(new IrLocalRef(this.Local(x)), new IrLocalRef(this.Local(y)), Signedness.Unsigned, point);
    this._answer = this._difference is null ? Truth.Unknown : Truth.True;
  }

}
