using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Recognize;

/// <summary>
/// The steps of <c>tests/features/recognize/rec-guarded-and-observed-facts.feature</c> (#2220): a C# function of
/// <c>uint x</c> and <c>uint y</c>, imported into the tree IR, a fact that <c>y</c> holds <c>x</c>, and the rules run
/// with it; the oracle of the differential step is the IR interpreter on the imported function.
/// </summary>
[Binding, Scope(Feature = "Guarded and observed facts")]
public sealed class GuardedFactSteps {

  private string _body = "r = (x << 8) | (y >> 24);";
  private FactStatus _status;
  private bool _thenBranch;
  private IrModule? _module;
  private OptimizationResult? _result;

  private IrFunction Function => this._module!.Functions.Single();

  private IrIf Arms => this._result!.Module.Functions.Single().Body.Statements.OfType<IrIf>().Single();

  private IEnumerable<RefusedRemark> Refusals => this._result!.Remarks.OfType<RefusedRemark>();

  [Given("^a function with \"(.*)\"$")]
  public void AFunction(string body) => this._body = body;

  [Given("^the fact y = x with status (Guarded|Observed)$")]
  public void TheFact(FactStatus status) => this._status = status;

  [Given("^the fact y = x with status (Guarded|Observed) and scope the then-branch$")]
  public void TheGuardedFact(FactStatus status) {
    this._status = status;
    this._thenBranch = true;
  }

  [When("^the rules run on \"(.*)\"$")]
  public void TheRulesRunOn(string body) {
    this._body = body;
    this.TheRulesRun();
  }

  [When("^the rules run$")]
  public void TheRulesRun() {
    this._module = PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap($"public static uint F(uint x, uint y) {{ uint r; {this._body} return r; }}"));
    var (x, y) = (this.Function.Parameters[0], this.Function.Parameters[1]);
    var check = this.Function.Body.Statements.OfType<IrIf>().SingleOrDefault();
    var fact = new IrValueFact(y, new IrLocalRef(x), this._status, this._status == FactStatus.Observed ? "profile" : "check") {
      Scope = this._thenBranch ? IrFactScope.Arm(check!.Condition, "2") : IrFactScope.Function
    };
    this._result = Optimizer.Run(this._module, RecognitionFixtures.Options with { Facts = new Dictionary<string, IReadOnlyList<IrValueFact>> { ["F"] = [fact] } });
  }

  [Then("^the then-branch holds a rotation of x by 8$")]
  public void ThenRotates() {
    var rotation = IrStatements.AllExpressions(this.Arms.Then).SelectMany(IrShape.Nodes).OfType<IrIntrinsic>().SingleOrDefault();
    Assert.That(rotation, Is.Not.Null, "no intrinsic in the then-branch");
    Assert.That(rotation!.Op, Is.EqualTo(IrIntrinsicOp.RotateLeft));
    Assert.That(rotation.Arguments[0], Is.EqualTo(new IrLocalRef(this.Function.Parameters[0])));
    Assert.That(rotation.Arguments[1], Is.InstanceOf<IrConst>().With.Property(nameof(IrConst.Value)).EqualTo(8));
  }

  [Then("^the else-branch still holds \"(.*)\"$")]
  public void ElseUnchanged(string expression) {
    var original = this.Function.Body.Statements.OfType<IrIf>().Single().Else!;
    Assert.That(this.Arms.Else, Is.EqualTo(original), $"the else-branch no longer holds {expression}");
    Assert.That(IrStatements.AllExpressions(this.Arms.Else!).SelectMany(IrShape.Nodes).OfType<IrIntrinsic>(), Is.Empty);
  }

  [Then("^the refusal detail is \"(.*)\"$")]
  public void RefusalDetail(string detail)
    => Assert.That(this.Refusals.Select(remark => (remark.Reason, remark.Detail)), Has.Member((RefusalReason.Proof, detail)));

  [Then("^both versions agree on (\\d+) inputs from seed (\\d+), half of them taking the then-branch$")]
  public void BothVersionsAgree(int count, int seed) {
    var random = new Random(seed);
    var mismatches = new List<string>();
    for (var run = 0; run < count; ++run) {
      var x = (uint)random.NextInt64(0, 1L << 32);
      var y = run % 2 == 0 ? x : (uint)random.NextInt64(0, 1L << 32);
      var (expected, actual) = (IrInterpreter.Call(this._module!, "F", [x, y]), IrInterpreter.Call(this._result!.Module, "F", [x, y]));
      if (!Equals(expected, actual))
        mismatches.Add($"F({x}, {y}): {actual}, expected {expected}");
    }

    Assert.That(mismatches, Is.Empty);
  }

  [Then("^no rewrite uses the fact$")]
  public void NoRewrite() => Assert.That(this._result!.Applications, Is.Empty);

  [Then("^the refusal detail names status \"(.*)\"$")]
  public void RefusalNamesStatus(string status)
    => Assert.That(this.Refusals.Where(remark => remark.Reason == RefusalReason.Proof).Select(remark => remark.Detail), Has.Some.Contains($"is {status} "));

}
