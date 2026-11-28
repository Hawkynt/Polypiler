using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Steps;

[Binding, Scope(Feature = "Variant tags beyond Visual Basic's scalars")]
public sealed class VariantTagSteps {

  private readonly List<IrExpr> _values = [];
  private readonly List<object?> _tags = [];
  private IReadOnlyList<string> _problems = [];

  private static IrModule Returning(IrType type, IrExpr value) => new("Tags", [new IrFunction("F", true, type, [], [], new IrBlock([new IrReturn(value)]))]);

  [Given("^a variant of the tag Sequence holding one element$")]
  public void Sequence() => this._values.Add(new IrVariantOf(IrVariantTag.Sequence,
    new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.Variant), [new IrVariantOf(IrVariantTag.I32, new IrConst(IrType.I32, 1))])));

  [Given("^a variant of the tag Undefined and a variant of the tag Null$")]
  public void Missing() => this._values.AddRange([new IrVariantOf(IrVariantTag.Undefined, null), new IrVariantOf(IrVariantTag.Null, null)]);

  [Given("^a variant of the tag Sequence holding the string " + StepText.Quoted + "$")]
  public void Wrong(string text) => this._values.Add(new IrVariantOf(IrVariantTag.Sequence, new IrStrConst(text)));

  [When("^the interpreter reads the tags? of (?:the variant|both variants)$")]
  public void Read() => this._tags.AddRange(this._values.Select(value => IrInterpreter.Call(Returning(IrType.I32, new IrVariantTagOf(value)), "F", [])));

  [When("^the module of the variant is verified$")]
  public void Verified() => this._problems = [.. IrVerifier.Verify(Returning(IrType.Variant, this._values.Single())).Select(problem => problem.Message)];

  [Then(@"^the variant tag is (\d+)$")]
  public void Tag(int tag) => Assert.That(this._tags, Is.EqualTo(new object[] { tag }));

  [Then(@"^the variant tags are (\d+) and (\d+)$")]
  public void Tags(int first, int second) => Assert.That(this._tags, Is.EqualTo(new object[] { first, second }));

  [Then("^the verifier reports " + StepText.Quoted + "$")]
  public void Reports(string reason) => Assert.That(this._problems, Has.Some.Contains(reason));

}
