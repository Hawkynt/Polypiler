using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// The elements of lists and maps of variants (#1977): a container built where it is assigned and used
/// only through its element operations, whose every stored element is a variant of one tag made of a
/// value, holds those values; any other use or store leaves it as it is. Built by hand around the
/// helpers of a Visual Basic module; every rewritten module verifies and computes what the module it
/// came from computes.
/// </summary>
[TestFixture]
public sealed class ContainerElementsTests {

  private static readonly IrLocal B = new("b", IrType.Bool);
  private static readonly IrType Variants = IrType.List(IrType.Variant);
  private static readonly IrType Table = IrType.Map(IrType.String, IrType.Variant, MapOrder.Insertion);
  private static readonly IrLocal L = new("l", Variants);
  private static readonly IrLocal M = new("m", Table);
  private static readonly IrLocal S = new("s", IrType.Variant);

  private static IrExpr Double(double value) => new IrVariantOf(IrVariantTag.F64, new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(value)));

  private static IrExpr Text(string value) => new IrVariantOf(IrVariantTag.String, new IrStrConst(value));

  private static IrExpr Plus(IrExpr left, IrExpr right) => new IrCall("PlyVarArith", IrType.Variant, [new IrConst(IrType.I16, 0), left, right]);

  private static IrExpr I32(int value) => new IrConst(IrType.I32, value);

  private static IrExpr Op(IrCollectionOp operation, IrType type, params IrExpr[] arguments) => new IrCollection(operation, type, arguments);

  private static IrExpr R(IrLocal local) => new IrLocalRef(local);

  private static IrStmt Do(IrExpr expression) => new IrExprStmt(expression);

  private static IrModule Module(IReadOnlyList<IrGlobal> globals, params IrFunction[] functions) {
    var result = VisualBasicFrontend.Import("H.bas", "Public Function G(a, b)\nG = a * b + a\nEnd Function\nPublic Function N(a)\nN = 1\nEnd Function\n", new VisualBasicImportOptions { Inference = VisualBasicInference.Dynamic });
    var module = result.Module! with { Functions = [.. result.Module!.Functions, .. functions], Globals = [.. result.Module!.Globals, .. globals] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return module;
  }

  private static IrModule Typed(IrModule module) {
    var typed = DeDynamicize.Run(module, VisualBasicFrontend.Semantics, DeDynamicizeOptions.Default);
    Assert.That(IrVerifier.Verify(typed), Is.Empty);
    foreach (var flag in new[] { true, false })
      Assert.That(IrInterpreter.Call(typed, "T", [flag]), Is.EqualTo(IrInterpreter.Call(module, "T", [flag])), $"T({flag})");
    return typed;
  }

  private static IrFunction T(IrModule module) => module.Functions.Single(function => function.Name == "T");

  private static IrType TypeOf(IrModule module, string local) => T(module).Locals.Single(candidate => candidate.Name == local).Type;

  /// <summary><c>T(b)</c> over a list: built, the statements given, then the sum of its first two elements.</summary>
  private static IrModule OfList(IrExpr built, params IrStmt[] statements) => OfList([], built, statements);

  private static IrModule OfList(IrLocal[] more, IrExpr built, params IrStmt[] statements) => Module([], new IrFunction("T", true, IrType.Variant, [B], [L, .. more], new IrBlock([
    new IrDeclare(L, built),
    .. statements,
    new IrReturn(Plus(Op(IrCollectionOp.ListGet, IrType.Variant, R(L), I32(0)), Op(IrCollectionOp.ListGet, IrType.Variant, R(L), I32(1))))
  ])));

  [Test]
  public void AListOfFractions_HoldsDoubles_AndItsReadsAreTyped() {
    var typed = Typed(OfList(Op(IrCollectionOp.ListNew, Variants),
      Do(Op(IrCollectionOp.ListAdd, IrType.Void, R(L), Double(1.5))),
      Do(Op(IrCollectionOp.ListInsert, IrType.Void, R(L), I32(0), Double(2))),
      Do(Op(IrCollectionOp.ListSet, IrType.Void, R(L), I32(1), Double(3))),
      Do(Op(IrCollectionOp.ListAdd, IrType.Void, R(L), Double(9))),
      Do(Op(IrCollectionOp.ListRemoveAt, IrType.Void, R(L), I32(2))),
      new IrIf(R(B), new IrBlock([Do(Op(IrCollectionOp.ListClear, IrType.Void, R(L))), Do(Op(IrCollectionOp.ListAdd, IrType.Void, R(L), Double(4))), Do(Op(IrCollectionOp.ListAdd, IrType.Void, R(L), Double(5)))]), null),
      Do(Op(IrCollectionOp.ListCount, IrType.I32, R(L)))));
    Assert.That(TypeOf(typed, "l"), Is.EqualTo(IrType.List(IrType.F64)));
    Assert.That(IrTree.Nodes(T(typed).Body).OfType<IrCall>().Select(call => call.Function), Has.Member("PlyCheckD"), "the sum of two elements is typed");
  }

  [Test]
  public void AListBuiltOfItems_HoldsThem() {
    var typed = Typed(OfList(Op(IrCollectionOp.ListOf, Variants, Double(1), Double(2))));
    Assert.That(TypeOf(typed, "l"), Is.EqualTo(IrType.List(IrType.F64)));
  }

  [Test]
  public void AListOfTwoKinds_OrOfAValueNoBoxMakes_StaysAListOfVariants() {
    Assert.That(TypeOf(Typed(OfList(Op(IrCollectionOp.ListOf, Variants, Double(1), Text("2")))), "l"), Is.EqualTo(Variants));
    Assert.That(TypeOf(Typed(OfList(Op(IrCollectionOp.ListOf, Variants, Double(1), new IrCall("N", IrType.Variant, [Double(1)])))), "l"), Is.EqualTo(Variants));
  }

  [Test]
  public void AListPassedOnOrAssignedAnotherList_StaysAListOfVariants() {
    var copy = new IrLocal("c", Variants);
    Assert.That(TypeOf(Typed(OfList(Op(IrCollectionOp.ListOf, Variants, Double(1), Double(2)), Do(new IrCall("N", IrType.Variant, [new IrVariantOf(IrVariantTag.I32, Op(IrCollectionOp.ListCount, IrType.I32, R(L)))])),
      new IrIf(R(B), new IrBlock([new IrAssign(L, Op(IrCollectionOp.ListOf, Variants, Double(3), Double(4)))]), null))), "l"), Is.EqualTo(IrType.List(IrType.F64)), "a count passed on and a new list assigned keep it typed");
    var typed = Typed(OfList([copy], Op(IrCollectionOp.ListOf, Variants, Double(1), Double(2)), new IrDeclare(copy, R(L))));
    Assert.That(TypeOf(typed, "l"), Is.EqualTo(Variants));
    Assert.That(TypeOf(typed, "c"), Is.EqualTo(Variants), "a copy of another list is no list it builds");
  }

  [Test]
  public void AListNeverStoredIn_StaysAListOfVariants() {
    var module = Module([], new IrFunction("T", true, IrType.Variant, [B], [L], new IrBlock([
      new IrDeclare(L, null),
      new IrAssign(L, Op(IrCollectionOp.ListNew, Variants)),
      new IrReturn(new IrVariantOf(IrVariantTag.I32, Op(IrCollectionOp.ListCount, IrType.I32, R(L))))
    ])));
    Assert.That(TypeOf(Typed(module), "l"), Is.EqualTo(Variants));
  }

  [Test]
  public void ALoopOverATypedList_BoxesEachElementForItsVariable() {
    var x = new IrLocal("x", IrType.Variant);
    var module = Module([], new IrFunction("T", true, IrType.Variant, [B], [L, S, x], new IrBlock([
      new IrDeclare(L, Op(IrCollectionOp.ListOf, Variants, Double(1), Double(2))),
      new IrDeclare(S, Double(0)),
      new IrForEachCollection(R(L), EnumerationMode.Checked, x, null, new IrBlock([new IrAssign(S, Plus(R(S), R(x)))])),
      new IrReturn(R(S))
    ])));
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "l"), Is.EqualTo(IrType.List(IrType.F64)));
    Assert.That(T(typed).Locals.Select(local => local.Name), Has.Member("xElement"));
  }

  [Test]
  public void AMapOfFractions_HoldsDoubles_AndALoopOverItsValuesBoxesThem() {
    var key = new IrLocal("k", IrType.String);
    var value = new IrLocal("v", IrType.Variant);
    var xElement = new IrLocal("vElement", IrType.Bool);
    var module = Module([], new IrFunction("T", true, IrType.Variant, [B], [M, S, key, value, xElement], new IrBlock([
      new IrDeclare(M, Op(IrCollectionOp.MapNew, Table)),
      Do(Op(IrCollectionOp.MapPut, IrType.Void, R(M), new IrStrConst("a"), Double(1.5))),
      Do(Op(IrCollectionOp.MapAdd, IrType.Void, R(M), new IrStrConst("b"), Double(2))),
      Do(Op(IrCollectionOp.MapTryAdd, IrType.Bool, R(M), new IrStrConst("b"), Double(7))),
      new IrIf(R(B), new IrBlock([Do(Op(IrCollectionOp.MapRemove, IrType.Bool, R(M), new IrStrConst("a")))]), null),
      Do(Op(IrCollectionOp.MapContainsKey, IrType.Bool, R(M), new IrStrConst("a"))),
      Do(Op(IrCollectionOp.MapCount, IrType.I32, R(M))),
      new IrDeclare(S, Op(IrCollectionOp.MapGet, IrType.Variant, R(M), new IrStrConst("b"))),
      new IrForEachCollection(R(M), EnumerationMode.Checked, key, value, new IrBlock([new IrAssign(S, Plus(R(S), R(value)))])),
      new IrForEachCollection(R(M), EnumerationMode.Checked, key, null, new IrBlock([])),
      new IrIf(R(B), new IrBlock([Do(Op(IrCollectionOp.MapClear, IrType.Void, R(M)))]), null),
      new IrReturn(R(S))
    ])));
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "m"), Is.EqualTo(IrType.Map(IrType.String, IrType.F64, MapOrder.Insertion)));
    Assert.That(T(typed).Locals.Select(local => local.Name), Has.Member("vElement2"), "the loop's new local takes a name no local has");
  }

  [Test]
  public void AGlobalListOfFractions_HoldsDoubles_UnlessAHelperUsesIt() {
    var global = new IrGlobal("list", Variants, Op(IrCollectionOp.ListOf, Variants, Double(1)));
    var other = new IrGlobal("other", Variants, new IrCollection(IrCollectionOp.ListFromArray, Variants, [new IrNewArray(IrType.Array(IrType.Variant), I32(0))]));
    var module = Module([global, other], new IrFunction("T", true, IrType.Variant, [B], [], new IrBlock([
      Do(Op(IrCollectionOp.ListAdd, IrType.Void, new IrGlobalRef(global), Double(2))),
      new IrIf(R(B), new IrBlock([new IrGlobalAssign(global, Op(IrCollectionOp.ListOf, Variants, Double(3), Double(4)))]), null),
      Do(Op(IrCollectionOp.ListAdd, IrType.Void, new IrGlobalRef(other), Double(2))),
      new IrReturn(Plus(Op(IrCollectionOp.ListGet, IrType.Variant, new IrGlobalRef(global), I32(0)), Op(IrCollectionOp.ListGet, IrType.Variant, new IrGlobalRef(global), I32(1))))
    ])));
    var typed = Typed(module);
    Assert.That(typed.Globals.Single(candidate => candidate.Name == "list").Type, Is.EqualTo(IrType.List(IrType.F64)));
    Assert.That(typed.Globals.Single(candidate => candidate.Name == "other").Type, Is.EqualTo(Variants), "a list its initializer does not build");
  }

  [Test]
  public void AListAClosureFills_HoldsWhatItStores() {
    var fill = new IrLocal("fill", IrType.Function(IrType.Void));
    var lambda = IrLambda.Of([], IrType.Void, [], new IrBlock([Do(Op(IrCollectionOp.ListAdd, IrType.Void, R(L), Double(5)))]));
    var module = Module([], new IrFunction("T", true, IrType.Variant, [B], [L, fill], new IrBlock([
      new IrDeclare(L, Op(IrCollectionOp.ListOf, Variants, Double(1))),
      new IrDeclare(fill, lambda),
      Do(new IrInvoke(IrType.Void, R(fill), [])),
      new IrReturn(Plus(Op(IrCollectionOp.ListGet, IrType.Variant, R(L), I32(0)), Op(IrCollectionOp.ListGet, IrType.Variant, R(L), I32(1))))
    ])));
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "l"), Is.EqualTo(IrType.List(IrType.F64)));
    Assert.That(IrTree.Nodes(T(typed).Body).OfType<IrLambda>().Single().Captures.Single().Type, Is.EqualTo(IrType.List(IrType.F64)));
  }

  [Test]
  public void AListBoundOrALoopsVariable_StaysAListOfVariants() {
    var lists = new IrLocal("lists", IrType.List(Variants));
    var each = new IrLocal("each", Variants);
    var bound = new IrLocal("bound", Variants);
    var module = Module([], new IrFunction("T", true, IrType.Variant, [B], [lists, each, bound], new IrBlock([
      new IrDeclare(lists, Op(IrCollectionOp.ListNew, IrType.List(Variants))),
      new IrForEachCollection(R(lists), EnumerationMode.Checked, each, null, new IrBlock([Do(Op(IrCollectionOp.ListAdd, IrType.Void, R(each), Double(1)))])),
      new IrDeclare(bound, null),
      Do(new IrBind(bound, Op(IrCollectionOp.ListNew, Variants))),
      Do(Op(IrCollectionOp.ListAdd, IrType.Void, R(bound), Double(1))),
      new IrReturn(Op(IrCollectionOp.ListGet, IrType.Variant, R(bound), I32(0)))
    ])));
    var typed = Typed(module);
    Assert.That(TypeOf(typed, "each"), Is.EqualTo(Variants));
    Assert.That(TypeOf(typed, "bound"), Is.EqualTo(Variants));
  }

  [Test]
  public void AListDeclaredWithoutAValue_ThenBuilt_HoldsWhatItIsBuiltOf() {
    var typed = Typed(Module([], new IrFunction("T", true, IrType.Variant, [B], [L], new IrBlock([
      new IrDeclare(L, null),
      new IrAssign(L, Op(IrCollectionOp.ListOf, Variants, Double(1), Double(2))),
      new IrReturn(Op(IrCollectionOp.ListGet, IrType.Variant, R(L), I32(1)))
    ]))));
    Assert.That(TypeOf(typed, "l"), Is.EqualTo(IrType.List(IrType.F64)));
  }

  [Test]
  public void AListOfAValueAndAMissingOne_OrOfAValueNoBoxMakes_StaysAListOfVariants() {
    var missing = OfList(Op(IrCollectionOp.ListOf, Variants, Double(1), new IrVariantOf(IrVariantTag.Empty, null)));
    Assert.That(TypeOf(ContainerElements.Run(missing, VisualBasicFrontend.Semantics), "l"), Is.EqualTo(Variants));
    var called = OfList(Op(IrCollectionOp.ListOf, Variants, Double(1), new IrCall("N", IrType.Variant, [Double(1)])));
    Assert.That(TypeOf(ContainerElements.Run(called, VisualBasicFrontend.Semantics), "l"), Is.EqualTo(Variants));
  }

  [Test]
  public void AListAStatementWritesOtherwiseThanByAnAssignment_StaysAListOfVariants() {
    var error = new IrLocal("error", IrType.Object(IrExceptionClass.Exception));
    var typed = Typed(OfList([error], Op(IrCollectionOp.ListOf, Variants, Double(1), Double(2)),
      new IrTry(new IrBlock([]), [new IrCatch(IrExceptionClass.Exception, error, null, new IrBlock([]))], null),
      new IrFor(new IrConst(IrType.Bool, 0), new IrBlock([]), new IrBlock([])) { PerIteration = [L] }));
    Assert.That(TypeOf(typed, "l"), Is.EqualTo(Variants), "a loop that gives every pass a list of its own");
  }

  [Test]
  public void AGlobalListWithoutAValue_OrOfIntegers_IsTypedByWhatItIsBuiltOf() {
    var later = new IrGlobal("later", Variants, null);
    var ints = new IrGlobal("ints", IrType.List(IrType.I32), Op(IrCollectionOp.ListOf, IrType.List(IrType.I32), I32(1)));
    var module = Module([later, ints], new IrFunction("T", true, IrType.Variant, [B], [], new IrBlock([
      new IrGlobalAssign(later, Op(IrCollectionOp.ListOf, Variants, Double(3))),
      Do(Op(IrCollectionOp.ListAdd, IrType.Void, new IrGlobalRef(ints), I32(2))),
      new IrReturn(Op(IrCollectionOp.ListGet, IrType.Variant, new IrGlobalRef(later), I32(0)))
    ])));
    var typed = Typed(module);
    Assert.That(typed.Globals.Single(candidate => candidate.Name == "later").Type, Is.EqualTo(IrType.List(IrType.F64)));
    Assert.That(typed.Globals.Single(candidate => candidate.Name == "ints").Type, Is.EqualTo(IrType.List(IrType.I32)));
  }

  [Test]
  public void AModuleWithoutContainersOfVariants_IsReturnedAsItIs() {
    var module = Module([], new IrFunction("T", true, IrType.Variant, [B], [], new IrBlock([new IrReturn(Double(1))])));
    Assert.That(ContainerElements.Run(module, VisualBasicFrontend.Semantics), Is.SameAs(module));
    Assert.That(() => ContainerElements.Run(null!, VisualBasicFrontend.Semantics), Throws.ArgumentNullException);
    Assert.That(() => ContainerElements.Run(module, null!), Throws.ArgumentNullException);
  }

}
