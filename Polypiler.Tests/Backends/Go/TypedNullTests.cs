using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A constant <c>null</c> that is read through has a type in Go, and a test of <c>null</c> for <c>null</c> is its
/// answer (#4124): what the shared passes leave of a parameter that is always <c>null</c>.
/// The packages are built and run in <c>tests/features/lang/go/be-go-decided-conditions.feature</c>.
/// </summary>
[TestFixture]
public sealed class TypedNullTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);

  private static readonly IrType _ints = IrType.List(IrType.I32);

  private static readonly IrLocal _i = L("i", IrType.I32);

  private static readonly IrNull _array = new(_bytes);

  private static readonly IrNull _list = new(_ints);

  private static readonly IrNull _text = new(IrType.String);

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static string Value(IrType result, IrExpr value) => Body(result, [_i], value);

  /// <summary>The package with or without the passes that answer a condition.</summary>
  private static string Written(IrModule module, TargetPassOptions passes)
    => GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, passes).Files.Single(file => file.Path == "m.go").Content;

  [Test]
  public void AReadThroughNull_NamesItsType() => Assert.Multiple(() => {
    Assert.That(Value(IrType.U8, new IrArrayLoad(_array, R(_i))), Does.Contain("[]uint8(nil)[i]"));
    Assert.That(Value(IrType.I32, Op(IrCollectionOp.ListGet, IrType.I32, _list, R(_i))), Does.Contain("(*(*[]int32)(nil))[i]"));
    Assert.That(Value(IrType.I32, Op(IrCollectionOp.ListCount, IrType.I32, _list)), Does.Contain("len(*(*[]int32)(nil))"));
    Assert.That(Value(IrType.I32, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [_text])), Does.Contain("(*(*string)(nil))"));
    Assert.That(Value(IrType.Bool, Op(IrCollectionOp.ListContains, IrType.Bool, _list, R(_i))), Does.Contain("slices.Contains(*(*[]int32)(nil), i)"));
  });

  [Test]
  public void AStoreThroughNull_NamesItsType() {
    var text = Emit(new IrModule("M", [Function("f", IrType.Void, [_i], new IrStore(_array, R(_i), C(IrType.U8, 1)))]));
    Assert.That(text, Does.Contain("[]uint8(nil)[i] = 1"));
  }

  [Test]
  public void AMemberOfNull_NamesItsType() {
    var field = new IrField("a", IrType.I32, false);
    var box = new IrClassType("Box");
    box.Define([field]);
    box.DefineMembers([], [], [], []);
    var text = Emit(new IrModule("M", [Function("f", IrType.I32, [], new IrReturn(new IrFieldLoad(new IrNull(IrType.Object(box)), field)))]) { Types = [box] });
    Assert.That(text, Does.Contain("(*Box)(nil).A"));
  }

  [Test]
  public void ACallOfNull_NamesItsType() {
    var type = IrType.Function(IrType.I32, IrType.I32);
    Assert.That(Value(IrType.I32, new IrInvoke(IrType.I32, new IrNull(type), [R(_i)])), Does.Contain("(func(int32) int32)(nil)(i)"));
  }

  [Test]
  public void AWalkOverNull_NamesItsType() {
    var (element, sum) = (L("x", IrType.I32), L("s", IrType.I32));
    var text = Emit(new IrModule("M", [Function("f", IrType.I32, [], new IrDeclare(sum, I(0)),
      new IrForEachCollection(_list, EnumerationMode.Live, element, null, Block(new IrAssign(sum, Bin(IrBinaryOp.Add, R(sum), R(element))))), new IrReturn(R(sum)))]));
    Assert.That(text, Does.Contain("(*[]int32)(nil)"));
    Assert.That(text, Does.Not.Contain("range nil").And.Not.Contain("*nil"));
  }

  [Test]
  public void ANullGoKnowsTheTypeOf_StaysNil() {
    var taken = Function("g", IrType.I32, [L("d", _bytes)], new IrReturn(I(1)));
    var text = Emit(new IrModule("M", [Function("f", _bytes, [_i], new IrExprStmt(new IrCall("g", IrType.I32, [_array])), new IrReturn(_array)), taken]));
    Assert.That(text, Does.Contain("G(nil)").And.Contain("return nil"));
    Assert.That(text, Does.Not.Contain("(nil)[").And.Not.Contain("[]uint8(nil)"));
  }

  /// <summary>The type of an element follows from the list it is sought in.</summary>
  [Test]
  public void ANullSoughtInAList_StaysNil() {
    var list = L("l", IrType.List(_ints));
    Assert.That(Body(IrType.Bool, [list], Op(IrCollectionOp.ListContains, IrType.Bool, R(list), _list)), Does.Contain("slices.Contains(*l, nil)"));
  }

  [Test]
  public void AGlobalThatReadsNull_NamesItsType() {
    var global = new IrGlobal("g", IrType.I32, Op(IrCollectionOp.ListCount, IrType.I32, _list));
    var text = Emit(new IrModule("M", [Function("f", IrType.I32, [], new IrReturn(new IrGlobalRef(global)))]) { Globals = [global] });
    Assert.That(text, Does.Contain("(*[]int32)(nil)"));
  }

  private static readonly IrExpr[] _tests = [
    new IrIsNull(_array), new IrIsNull(_list), new IrIsNull(_text), new IrReferenceEquals(_array, _array), new IrReferenceEquals(_list, _list),
    new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [_text, _text])
  ];

  [TestCaseSource(nameof(_tests))]
  public void ATestOfNullForNull_IsItsAnswer(IrExpr test) {
    var module = new IrModule("M", [Function("f", IrType.I32, [_i], new IrIf(new IrUnary(IrUnaryOp.LogicalNot, test), Block(new IrReturn(I(7))), null), new IrIf(test, Block(new IrReturn(I(1))), null), new IrReturn(I(2)))]);
    var (folded, kept) = (Written(module, TargetPassOptions.Default), Written(module, TargetPassOptions.None));
    Assert.Multiple(() => {
      Assert.That(folded, Does.Contain("return 1"));
      Assert.That(folded, Does.Not.Contain("nil").And.Not.Contain("return 7").And.Not.Contain("return 2"));
      Assert.That(kept, Does.Contain("if true {").And.Contain("return 7").And.Contain("return 2"));
      Assert.That(kept, Does.Not.Contain("nil"));
    });
  }

  [Test]
  public void ATestOfAVariableForNull_Stays() {
    var data = L("d", _bytes);
    foreach (var test in new IrExpr[] { new IrIsNull(R(data)), new IrReferenceEquals(R(data), _array), new IrReferenceEquals(_array, R(data)) })
      Assert.That(Body(IrType.Bool, [data], test), Does.Contain("d == nil"));
  }

}
