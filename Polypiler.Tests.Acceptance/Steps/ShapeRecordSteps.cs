using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Steps;

[Binding, Scope(Feature = "Structural shapes as records")]
public sealed class ShapeRecordSteps {

  private static readonly IrType _map = IrVariants.PayloadType(IrVariantTag.Map)!;
  private IrModule? _module;
  private IrModule? _typed;
  private IReadOnlyList<ShapeRefusal> _refusals = [];

  private static IrExpr Map(IrLocal local) => new IrVariantValue(new IrLocalRef(local), IrVariantTag.Map);

  private static IEnumerable<IrStmt> Site(IrLocal local, params (string Key, int Value)[] fields)
    => fields.Select(field => (IrStmt)new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Map(local), new IrStrConst(field.Key), new IrVariantOf(IrVariantTag.I32, new IrConst(IrType.I32, field.Value))])))
      .Prepend(new IrAssign(local, new IrVariantOf(IrVariantTag.Map, new IrCollection(IrCollectionOp.MapNew, _map, []))));

  private static IrExpr Get(IrLocal local, IrExpr key) => new IrVariantValue(new IrCollection(IrCollectionOp.MapGet, IrType.Variant, [Map(local), key]), IrVariantTag.I32);

  [Given("^two allocation sites \\{x: 1, y: 2\\} and \\{x: 3, y: 4\\} reaching the variable p$")]
  public void TwoSites() {
    var c = new IrLocal("c", IrType.Bool);
    var p = new IrLocal("p", IrType.Variant);
    this._module = new("Shapes", [new IrFunction("F", true, IrType.I32, [c], [p], new IrBlock([
      new IrDeclare(p, null),
      new IrIf(new IrLocalRef(c), new IrBlock([.. Site(p, ("x", 1), ("y", 2))]), new IrBlock([.. Site(p, ("x", 3), ("y", 4))])),
      new IrReturn(new IrBinary(IrBinaryOp.Add, Get(p, new IrStrConst("x")), Get(p, new IrStrConst("y"))))
    ]))]);
  }

  [Given("^an allocation site \\{x: 1\\} of o read with a computed key$")]
  public void Computed() {
    var k = new IrLocal("k", IrType.String);
    var o = new IrLocal("o", IrType.Variant);
    this._module = new("Shapes", [new IrFunction("F", true, IrType.I32, [k], [o], new IrBlock([
      new IrDeclare(o, null), .. Site(o, ("x", 1)), new IrReturn(Get(o, new IrLocalRef(k)))
    ]))]);
  }

  [When("^the module of the shapes is de-dynamicized$")]
  public void DeDynamicized() {
    Assert.That(IrVerifier.Verify(this._module!), Is.Empty);
    this._refusals = ShapeRecords.Run(this._module!).Refusals;
    this._typed = DeDynamicize.Run(this._module!, VisualBasicFrontend.Semantics, DeDynamicizeOptions.Default);
    Assert.That(IrVerifier.Verify(this._typed), Is.Empty);
  }

  [Then("^p has the type of one generated class with the fields x and y of type i32$")]
  public void OneClass() {
    var shape = this._typed!.Types.OfType<IrClassType>().Single();
    Assert.That(shape.IsShape, Is.True);
    Assert.That(shape.Fields.Select(field => (field.Name, field.Type)), Is.EqualTo(new[] { ("x", IrType.I32), ("y", IrType.I32) }));
    Assert.That(this._typed.Functions.Single(function => function.Name == "F").Locals.Single(local => local.Name == "p").Type, Is.EqualTo(IrType.Object(shape)));
  }

  [Then("^o stays a variant map for a computed key$")]
  public void StaysAMap() {
    Assert.That(this._typed!.Types, Is.Empty);
    Assert.That(this._refusals.Select(refusal => (refusal.Local, refusal.Reason)), Is.EqualTo(new[] { ("o", ShapeDisqualifier.ComputedKey) }));
  }

}
