using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using static Polypiler.Backends.Testing.ShapeCases;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Tests.Analysis.Dynamic;

/// <summary>
/// Structural shapes become generated records (#1588): maps of the variant tag <c>Map</c> built with
/// constant keys and used only through them become a class with a field per key, shared by the
/// places a copy connects; every disqualifier keeps the map and is named; the records compute what
/// the maps computed in the interpreter.
/// </summary>
[TestFixture]
public sealed class ShapeTests {

  private static readonly IrLocal C = new("c", IrType.Bool);

  private static ShapeResult Shapes(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var result = ShapeRecords.Run(module);
    Assert.That(IrVerifier.Verify(result.Module), Is.Empty);
    return result;
  }

  private static void Same(IrModule before, IrModule after, params object[][] calls) {
    foreach (var arguments in calls)
      Assert.That(IrInterpreter.Call(after, "F", arguments), Is.EqualTo(IrInterpreter.Call(before, "F", arguments)), string.Join(", ", arguments));
  }

  [Test]
  public void TwoLiteralsOfTheSameKeys_ShareOneRecord() {
    var module = TwoLiterals();
    var result = Shapes(module);
    var shape = result.Module.Types.OfType<IrClassType>().Single();
    Assert.That((shape.Name, shape.IsShape, shape.IsSealed), Is.EqualTo(("FPShape", true, true)));
    Assert.That(shape.Fields.Select(field => (field.Name, field.Type)), Is.EqualTo(new[] { ("x", IrType.I32), ("y", IrType.I32) }));
    Assert.That(result.Module.Functions.Single(function => function.Name == "F").Locals.Single().Type, Is.EqualTo(IrType.Object(shape)));
    Assert.That(result.Refusals, Is.Empty);
    Same(module, result.Module, [true], [false]);
    Assert.That(TypeReport.LevelOf(IrType.Object(shape)), Is.EqualTo(TypeLevel.Shape));
  }

  [Test]
  public void TheDeDynamicization_MakesTheRecord_AndTypesItsReads() {
    var module = TwoLiterals();
    var typed = DeDynamicize.Run(module, VisualBasicFrontend.Semantics, DeDynamicizeOptions.Default);
    Assert.That(IrVerifier.Verify(typed), Is.Empty);
    Assert.That(typed.Types.OfType<IrClassType>().Single().IsShape, Is.True);
    Assert.That(IrTree.Nodes(typed.Functions.Single(function => function.Name == "F").Body).OfType<IrVariantValue>(), Is.Empty, "the field reads unbox nothing");
    Same(module, typed, [true], [false]);
  }

  [Test]
  public void OneField_AndNoField_AreRecordsToo() {
    var p = new IrLocal("p", IrType.Variant);
    var q = new IrLocal("q", IrType.Variant);
    var module = new IrModule("Shapes", [Function("F", IrType.I32, [], [p, q], [.. Site(p, ("x", Boxed(7))), .. Site(q), new IrReturn(Number(Get(p, "x")))])]);
    var result = Shapes(module);
    Assert.That(result.Module.Types.OfType<IrClassType>().Select(type => type.Fields.Count), Is.EquivalentTo(new[] { 1, 0 }));
    Same(module, result.Module, []);
  }

  [Test]
  public void ACopy_SharesTheObject_AsTheMapIsAReference() {
    var a = new IrLocal("a", IrType.Variant);
    var b = new IrLocal("b", IrType.Variant);
    var module = new IrModule("Shapes", [Function("F", IrType.I32, [], [a, b], [
      .. Site(b, ("x", Boxed(1))), new IrAssign(a, new IrLocalRef(b)), Put(a, "x", Boxed(2)), new IrReturn(Number(Get(b, "x")))
    ])]);
    var result = Shapes(module);
    Assert.That(result.Module.Types, Has.Count.EqualTo(1));
    Assert.That(IrInterpreter.Call(result.Module, "F", []), Is.EqualTo(2));
    Same(module, result.Module, []);
  }

  [Test]
  public void TwoPlacesOfTheSameFields_ShareTheClass() {
    var p = new IrLocal("p", IrType.Variant);
    var q = new IrLocal("q", IrType.Variant);
    var module = new IrModule("Shapes", [Function("F", IrType.I32, [], [p, q], [
      .. Site(p, ("x", Boxed(1))), .. Site(q, ("x", Boxed(2))), new IrReturn(new IrBinary(IrBinaryOp.Add, Number(Get(p, "x")), Number(Get(q, "x"))))
    ])]);
    var result = Shapes(module);
    Assert.That(result.Module.Types, Has.Count.EqualTo(1));
    Same(module, result.Module, []);
  }

  [Test]
  public void AClassNamedLikeTheShape_LeavesItAnotherName() {
    var taken = TwoLiterals() with { Types = [Named("FPShape")] };
    Assert.That(Shapes(taken).Module.Types.OfType<IrClassType>().Last().Name, Is.EqualTo("FPShape2"));
  }

  private static IrClassType Named(string name) {
    var type = new IrClassType(name);
    type.Inherit(null, []);
    type.Define([]);
    type.DefineMembers([], [], [], []);
    return type;
  }

  private static IEnumerable<TestCaseData> Disqualifiers() {
    var p = new IrLocal("p", IrType.Variant);
    var k = new IrLocal("k", IrType.String);
    IrStmt[] Start() => [.. Site(p, ("x", Boxed(1)))];
    IrExpr ReadX() => Number(Get(p, "x"));
    yield return new TestCaseData((IrStmt[])[.. Start(), new IrReturn(Number(new IrCollection(IrCollectionOp.MapGet, IrType.Variant, [Map(p), new IrLocalRef(k)])))], ShapeDisqualifier.ComputedKey).SetName("{m}(ComputedGet)");
    yield return new TestCaseData((IrStmt[])[.. Start(), new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [Map(p), new IrLocalRef(k), Boxed(2)])), new IrReturn(ReadX())], ShapeDisqualifier.ComputedKey).SetName("{m}(ComputedPut)");
    yield return new TestCaseData((IrStmt[])[.. Start(), new IrExprStmt(new IrCollection(IrCollectionOp.MapRemove, IrType.Bool, [Map(p), new IrStrConst("x")])), new IrReturn(I(0))], ShapeDisqualifier.ChangedKeys).SetName("{m}(Delete)");
    yield return new TestCaseData((IrStmt[])[.. Start(), new IrIf(new IrLocalRef(C), new IrBlock([Put(p, "y", Boxed(2))]), null), new IrReturn(ReadX())], ShapeDisqualifier.ChangedKeys).SetName("{m}(AddedKey)");
    yield return new TestCaseData((IrStmt[])[.. Start(), new IrReturn(new IrCollection(IrCollectionOp.MapCount, IrType.I32, [Map(p)]))], ShapeDisqualifier.Enumerated).SetName("{m}(Enumeration)");
    yield return new TestCaseData((IrStmt[])[.. Start(), new IrReturn(new IrVariantTagOf(new IrLocalRef(p)))], ShapeDisqualifier.Escapes).SetName("{m}(Escape)");
    yield return new TestCaseData((IrStmt[])[.. Start(), Put(p, "x", new IrVariantOf(IrVariantTag.String, new IrStrConst("a"))), new IrReturn(I(0))], ShapeDisqualifier.UntypedField).SetName("{m}(TwoTags)");
    yield return new TestCaseData((IrStmt[])[.. Start(), Put(p, "x", new IrVariantOf(IrVariantTag.Null, null)), new IrReturn(I(0))], ShapeDisqualifier.UntypedField).SetName("{m}(MissingValue)");
    yield return new TestCaseData((IrStmt[])[.. Start(), new IrAssign(p, new IrVariantOf(IrVariantTag.I32, I(3))), new IrReturn(I(0))], ShapeDisqualifier.Escapes).SetName("{m}(OtherValue)");
    var q = new IrLocal("q", IrType.Variant);
    yield return new TestCaseData((IrStmt[])[.. Start(), .. Site(q, ("y", Boxed(1))), new IrIf(new IrLocalRef(C), new IrBlock([new IrAssign(q, new IrLocalRef(p))]), null), new IrReturn(I(0))], ShapeDisqualifier.DifferentKeys).SetName("{m}(DifferentKeys)");
  }

  [TestCaseSource(nameof(Disqualifiers))]
  public void ADisqualifier_KeepsTheMap_AndIsNamed(IrStmt[] body, ShapeDisqualifier reason) {
    var p = new IrLocal("p", IrType.Variant);
    var q = new IrLocal("q", IrType.Variant);
    var k = new IrLocal("k", IrType.String);
    var module = new IrModule("Shapes", [Function("F", IrType.I32, [C, k], [p, q], body)]);
    var result = Shapes(module);
    Assert.That(result.Module.Types, Is.Empty);
    Assert.That(result.Refusals.Select(refusal => refusal.Reason), Has.Some.EqualTo(reason));
    Assert.That(result.Refusals.Select(refusal => (refusal.Function, refusal.Local)), Has.Some.EqualTo(("F", "p")));
  }

  [Test]
  public void AModuleWithoutMaps_IsTheSameObject() {
    var x = new IrLocal("x", IrType.Variant);
    var module = new IrModule("M", [Function("F", IrType.Variant, [x], [], [new IrReturn(new IrLocalRef(x))])]);
    Assert.That(ShapeRecords.Run(module).Module, Is.SameAs(module));
    Assert.That(() => ShapeRecords.Run(null!), Throws.ArgumentNullException);
  }

  [Test]
  public void TheModuleFormat_KeepsTheShape() {
    var shaped = Shapes(TwoLiterals()).Module;
    var read = IrModuleFormat.Read(IrModuleFormat.Write(shaped));
    Assert.That(read.Types.OfType<IrClassType>().Single().IsShape, Is.True);
    Assert.That(IrModuleFormat.Write(read), Is.EqualTo(IrModuleFormat.Write(shaped)));
  }

}
