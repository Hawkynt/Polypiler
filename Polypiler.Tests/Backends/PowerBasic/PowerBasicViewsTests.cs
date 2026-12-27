using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Passes;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// #3587: a view of an array that one operation takes as it is made is a copy or a loop. Test design
/// 1: a copy, a fill and an array of a part are rewritten with the bounds tests of <c>AsSpan</c>;
/// 2: a view of a value that is not a name, a view inside a lambda and a module without views stay.
/// </summary>
[TestFixture]
public sealed class PowerBasicViewsTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);

  private static IrExpr View(IrExpr array, params IrExpr[] bounds) => new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [array, .. bounds]);

  private static IrConst I32(int value) => new(IrType.I32, value);

  private static IrModule Module(IrType returns, IrLocal[] parameters, params IrStmt[] body)
    => new("M", [new IrFunction("F", true, returns, parameters, [], new IrBlock(body))]);

  private static object[] Nodes(IrModule module) => [.. module.Functions.SelectMany(function => Walk(function.Body))];

  private static IEnumerable<object> Walk(IrStmt statement) {
    yield return statement;
    foreach (var node in IrTree.Expressions(statement).SelectMany(Walk))
      yield return node;
    // A block is its own block: its statements are walked, not the block again.
    IReadOnlyList<IrBlock> blocks = statement is IrBlock block ? [block] : IrTree.Blocks(statement);
    foreach (var node in blocks.SelectMany(inner => inner.Statements).SelectMany(Walk))
      yield return node;
  }

  private static IEnumerable<object> Walk(IrExpr expression) {
    yield return expression;
    if (expression is IrBlockValue value)
      foreach (var node in Walk(value.Body))
        yield return node;
    foreach (var node in IrTree.Operands(expression).SelectMany(Walk))
      yield return node;
  }

  [Test]
  public void CopyBetweenViews_IsAnArrayCopyAfterTheBoundsTests() {
    var (a, b) = (new IrLocal("a", _bytes), new IrLocal("b", _bytes));
    var module = Module(IrType.Void, [a, b], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(new IrLocalRef(a)), View(new IrLocalRef(b), I32(1))])));
    var run = PowerBasicViews.Run(module);
    var nodes = Nodes(run);
    Assert.That(nodes.OfType<IrIntrinsic>().Select(intrinsic => intrinsic.Op), Has.Member(IrIntrinsicOp.ArrayCopy).And.No.Member(IrIntrinsicOp.ViewOf));
    Assert.That(nodes.OfType<IrThrow>().Count(), Is.EqualTo(3));
    Assert.That(PowerBasicEmitter.Check(PowerBasicViews.Run(module), PowerBasicProfile.Default), Is.Empty);
  }

  private static IrExpr Slice(IrExpr view, params IrExpr[] bounds) => new IrIntrinsic(IrIntrinsicOp.Slice, IrType.Span(IrType.U8), [view, .. bounds]);

  [TestCase(1)]
  [TestCase(2)]
  public void CopyIntoASliceOfAWholeArray_IsAnArrayCopyIntoItsPart(int bounds) {
    // $concat of the JavaScript frontend copies the second array into joined.AsSpan().Slice(a.Length) (#3742).
    var (a, b) = (new IrLocal("a", _bytes), new IrLocal("b", _bytes));
    IrExpr[] part = bounds == 1 ? [new IrArrayLength(new IrLocalRef(a))] : [I32(1), I32(2)];
    var module = Module(IrType.Void, [a, b], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(new IrLocalRef(a)), Slice(View(new IrLocalRef(b)), part)])));
    var nodes = Nodes(PowerBasicViews.Run(module));
    Assert.That(nodes.OfType<IrIntrinsic>().Select(intrinsic => intrinsic.Op), Has.Member(IrIntrinsicOp.ArrayCopy).And.No.Member(IrIntrinsicOp.Slice).And.No.Member(IrIntrinsicOp.ViewOf));
    Assert.That(PowerBasicEmitter.Check(PowerBasicViews.Run(module), PowerBasicProfile.Default), Is.Empty);
  }

  [Test]
  public void SliceOfAPart_OrWithAWideBound_Stays() {
    var (a, b) = (new IrLocal("a", _bytes), new IrLocal("b", _bytes));
    IrModule Copy(IrExpr target) => Module(IrType.Void, [a, b], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(new IrLocalRef(a)), target])));
    var ofPart = Copy(Slice(View(new IrLocalRef(b), I32(1)), I32(1)));
    Assert.That(PowerBasicViews.Run(ofPart), Is.SameAs(ofPart));
    var wide = Copy(Slice(View(new IrLocalRef(b)), new IrConst(IrType.I64, 1)));
    Assert.That(PowerBasicViews.Run(wide), Is.SameAs(wide));
  }

  [Test]
  public void FillOfAPart_IsALoopOverIt() {
    var a = new IrLocal("a", _bytes);
    var module = Module(IrType.Void, [a], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [View(new IrLocalRef(a), I32(1), I32(2)), new IrConst(IrType.U8, 7)])));
    var nodes = Nodes(PowerBasicViews.Run(module));
    Assert.That(nodes.OfType<IrWhile>(), Has.Exactly(1).Items);
    Assert.That(nodes.OfType<IrStore>(), Has.Exactly(1).Items);
    Assert.That(PowerBasicEmitter.Check(PowerBasicViews.Run(module), PowerBasicProfile.Default), Is.Empty);
  }

  [Test]
  public void ArrayOfAPart_IsANewArrayThePartIsCopiedInto() {
    var a = new IrLocal("a", _bytes);
    var module = Module(_bytes, [a], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewToArray, _bytes, [View(new IrLocalRef(a), I32(1))])));
    var nodes = Nodes(PowerBasicViews.Run(module));
    Assert.That(nodes.OfType<IrBlockValue>(), Has.Exactly(1).Items);
    Assert.That(nodes.OfType<IrNewArray>(), Has.Exactly(1).Items);
    // The block value is lowered before the backend writes it, as Legalize does.
    Assert.That(PowerBasicEmitter.Check(IrBlockValues.Lower(PowerBasicViews.Run(module), IrBlockValueForms.None), PowerBasicProfile.Default), Is.Empty);
  }

  [Test]
  public void ViewsOfAGlobal_AndOfAFieldInANestedBlock_AreRewritten() {
    var rec = new IrClassType("Rec");
    var data = new IrField("Data", _bytes, false);
    rec.Define([data]);
    rec.Inherit(null, []);
    var r = new IrLocal("r", IrType.Object(rec));
    var global = new IrGlobalRef(new IrGlobal("G", _bytes, null));
    var module = Module(IrType.Void, [r], new IrBlock([
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(global), View(new IrFieldLoad(new IrLocalRef(r), data))]))]));
    var nodes = Nodes(PowerBasicViews.Run(module));
    Assert.That(nodes.OfType<IrIntrinsic>().Select(intrinsic => intrinsic.Op), Has.Member(IrIntrinsicOp.ArrayCopy).And.No.Member(IrIntrinsicOp.ViewCopy));
  }

  [Test]
  public void FunctionWithoutViews_StaysBesideOneThatHasThem() {
    var a = new IrLocal("a", _bytes);
    var plain = new IrFunction("G", true, IrType.Void, [a], [], new IrBlock([new IrReturn(null)]));
    var module = Module(IrType.Void, [a], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [View(new IrLocalRef(a)), new IrConst(IrType.U8, 0)])));
    module = module with { Functions = [.. module.Functions, plain] };
    var run = PowerBasicViews.Run(module);
    Assert.That(run.Functions[1], Is.SameAs(plain));
    Assert.That(run.Functions[0], Is.Not.SameAs(module.Functions[0]));
  }

  [Test]
  public void ViewHeldInAVariable_OrOfAList_Stays() {
    var a = new IrLocal("a", _bytes);
    var span = new IrLocal("s", IrType.Span(IrType.U8));
    var held = Module(IrType.Void, [a, span], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [new IrLocalRef(span), View(new IrLocalRef(a))])));
    Assert.That(PowerBasicViews.Run(held), Is.SameAs(held));
    var list = new IrLocal("l", IrType.List(IrType.U8));
    var ofList = Module(IrType.Void, [list], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [View(new IrLocalRef(list)), new IrConst(IrType.U8, 0)])));
    Assert.That(PowerBasicViews.Run(ofList), Is.SameAs(ofList));
  }

  [Test]
  public void CopyOrFillOfAViewOfNoName_Stays() {
    var a = new IrLocal("a", _bytes);
    var made = new IrNewArray(_bytes, I32(3));
    var copy = Module(IrType.Void, [a], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(new IrLocalRef(a)), View(made)])));
    Assert.That(PowerBasicViews.Run(copy), Is.SameAs(copy));
    var fromUnnamed = Module(IrType.Void, [a], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(made), View(new IrLocalRef(a))])));
    Assert.That(PowerBasicViews.Run(fromUnnamed), Is.SameAs(fromUnnamed));
    var fill = Module(IrType.Void, [a], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [View(made), new IrConst(IrType.U8, 0)])));
    Assert.That(PowerBasicViews.Run(fill), Is.SameAs(fill));
  }

  /// <summary>
  /// #3781: <c>state[i].slice()</c> - an array of a part of an element of a list of arrays is a new array the part is
  /// copied into; an index that is no name or constant is computed once, into a temporary, before the part's bounds.
  /// </summary>
  [Test]
  public void ArrayOfAPartOfAnElement_IsANewArray_ItsIndexComputedOnce() {
    var listType = IrType.List(_bytes);
    var (rows, i) = (new IrLocal("rows", listType), new IrLocal("i", IrType.I32));
    IrModule Made(IrExpr index) => Module(_bytes, [rows, i], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewToArray, _bytes, [View(new IrCollection(IrCollectionOp.ListGet, _bytes, [new IrLocalRef(rows), index]), I32(1))])));
    var named = PowerBasicViews.Run(Made(new IrLocalRef(i)));
    Assert.That(Nodes(named).OfType<IrIntrinsic>().Select(intrinsic => intrinsic.Op), Has.Member(IrIntrinsicOp.ArrayCopy).And.No.Member(IrIntrinsicOp.ViewOf));
    Assert.That(Nodes(named).OfType<IrDeclare>().Select(declare => declare.Local.Name), Has.None.StartsWith("pvindex"));
    Assert.That(PowerBasicEmitter.Check(IrBlockValues.Lower(named, IrBlockValueForms.None), PowerBasicProfile.Default), Is.Empty);

    var computed = PowerBasicViews.Run(Made(new IrBinary(IrBinaryOp.Add, new IrLocalRef(i), I32(1))));
    var first = Nodes(computed).OfType<IrDeclare>().First();
    Assert.That(first.Local.Name, Does.StartWith("pvindex"));
    Assert.That(Nodes(computed).OfType<IrBinary>().Count(binary => binary.Op == IrBinaryOp.Add && binary.Left is IrLocalRef { Local.Name: "i" }), Is.EqualTo(1), "the index is computed once");
    Assert.That(PowerBasicEmitter.Check(IrBlockValues.Lower(computed, IrBlockValueForms.None), PowerBasicProfile.Default), Is.Empty);

    var element = new IrArrayLoad(new IrLocalRef(new IrLocal("table", IrType.Array(_bytes))), I32(0));
    var ofArray = Module(_bytes, [], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewToArray, _bytes, [View(element)])));
    Assert.That(Nodes(PowerBasicViews.Run(ofArray)).OfType<IrIntrinsic>().Select(intrinsic => intrinsic.Op), Has.Member(IrIntrinsicOp.ArrayCopy), "an element of an array of arrays too");
  }

  [Test]
  public void ViewOfAValueThatIsNoName_OrInALambda_OrOfLongBounds_Stays() {
    var a = new IrLocal("a", _bytes);
    var made = new IrNewArray(_bytes, I32(3));
    var unnamed = Module(IrType.Void, [a], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [View(made), new IrConst(IrType.U8, 0)])));
    Assert.That(PowerBasicViews.Run(unnamed), Is.SameAs(unnamed), "a fill of a view of no name");
    var wide = Module(_bytes, [a], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewToArray, _bytes, [View(new IrLocalRef(a), new IrConst(IrType.I64, 1))])));
    Assert.That(PowerBasicViews.Run(wide), Is.SameAs(wide));
    var lambda = new IrLambda(IrType.Function(IrType.Void), [a], [], [], new IrBlock([new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [View(new IrLocalRef(a)), new IrConst(IrType.U8, 0)]))]));
    var inLambda = Module(IrType.Void, [a], new IrExprStmt(new IrInvoke(IrType.Void, lambda, [])));
    Assert.That(PowerBasicViews.Run(inLambda), Is.SameAs(inLambda));
    Assert.That(() => PowerBasicViews.Run(null!), Throws.ArgumentNullException);
  }

}
