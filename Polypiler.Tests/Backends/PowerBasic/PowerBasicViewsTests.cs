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
/// 2: a view of a value that is not a name, a view inside a lambda and a module without views stay;
/// 3: a part of a part is one part, tested against the part it is cut from;
/// 4: a bound, a second view or a value that may give the array's name another array leaves the view the array it had.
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
    // The part of the target and the target too short: a whole array is no part to test.
    Assert.That(nodes.OfType<IrThrow>().Count(), Is.EqualTo(2));
    Assert.That(PowerBasicEmitter.Check(PowerBasicViews.Run(module), PowerBasicProfile.Default), Is.Empty);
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
  /// copied into; the element is held first, so that its index is computed once and before the part's bounds.
  /// </summary>
  [Test]
  public void ArrayOfAPartOfAnElement_IsANewArray_ItsIndexComputedOnce() {
    var listType = IrType.List(_bytes);
    var (rows, i) = (new IrLocal("rows", listType), new IrLocal("i", IrType.I32));
    IrModule Made(IrExpr index) => Module(_bytes, [rows, i], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewToArray, _bytes, [View(new IrCollection(IrCollectionOp.ListGet, _bytes, [new IrLocalRef(rows), index]), I32(1))])));
    var named = PowerBasicViews.Run(Made(new IrLocalRef(i)));
    Assert.That(Nodes(named).OfType<IrIntrinsic>().Select(intrinsic => intrinsic.Op), Has.Member(IrIntrinsicOp.ArrayCopy).And.No.Member(IrIntrinsicOp.ViewOf));
    Assert.That(PowerBasicEmitter.Check(IrBlockValues.Lower(named, IrBlockValueForms.None), PowerBasicProfile.Default), Is.Empty);

    var computed = PowerBasicViews.Run(Made(new IrBinary(IrBinaryOp.Add, new IrLocalRef(i), I32(1))));
    var first = Nodes(computed).OfType<IrDeclare>().First();
    Assert.That(first.Local.Name, Does.StartWith("pvheld"));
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

  private static IrExpr Slice(IrExpr view, params IrExpr[] bounds) => new IrIntrinsic(IrIntrinsicOp.Slice, IrType.Span(IrType.U8), [view, .. bounds]);

  /// <summary>The place <c>set(source, offset)</c> of JavaScript and a joined array of a spread write to: a slice of a view of the whole array.</summary>
  [Test]
  public void CopyIntoASliceOfAView_IsAnArrayCopyTestedAgainstThePart() {
    var (a, b) = (new IrLocal("a", _bytes), new IrLocal("b", _bytes));
    var module = Module(IrType.Void, [a, b], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(new IrLocalRef(a)), Slice(View(new IrLocalRef(b), I32(1)), I32(2), I32(1))])));
    var run = PowerBasicViews.Run(module);
    var nodes = Nodes(run);
    Assert.That(nodes.OfType<IrIntrinsic>().Select(intrinsic => intrinsic.Op), Is.EqualTo(new[] { IrIntrinsicOp.ArrayCopy }));
    // The part, the part of it and the target too short: a view of a whole array needs no test of its own.
    Assert.That(nodes.OfType<IrThrow>().Count(), Is.EqualTo(3));
    Assert.That(PowerBasicEmitter.Check(run, PowerBasicProfile.Default), Is.Empty);
  }

  [Test]
  public void SliceOfAViewOfNoName_OrByLongBounds_Stays() {
    var a = new IrLocal("a", _bytes);
    var unnamed = Module(_bytes, [a], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewToArray, _bytes, [Slice(View(new IrNewArray(_bytes, I32(3))), I32(1))])));
    Assert.That(PowerBasicViews.Run(unnamed), Is.SameAs(unnamed));
    var wide = Module(_bytes, [a], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewToArray, _bytes, [Slice(View(new IrLocalRef(a)), new IrConst(IrType.I64, 1))])));
    Assert.That(PowerBasicViews.Run(wide), Is.SameAs(wide));
  }

  /// <summary>
  /// A call in a bound, in the second view or in the value may give a field another array, and a statement
  /// inside an expression a variable: the view keeps the array it was made of. A call changes no variable
  /// and no global the module never assigns.
  /// </summary>
  [TestCase("bound", 1)]
  [TestCase("value", 1)]
  [TestCase("source", 1)]
  [TestCase("target", 2)]
  [TestCase("array", 1)]
  [TestCase("quiet", 0)]
  [TestCase("global and call", 0)]
  [TestCase("variable and call", 0)]
  [TestCase("variable and statement", 1)]
  public void ArrayTheRestOfTheOperationMayReplace_IsHeldFirst(string where, int held) {
    var rec = new IrClassType("Rec");
    var (first, second) = (new IrField("First", _bytes, false), new IrField("Second", _bytes, false));
    rec.Define([first, second]);
    rec.Inherit(null, []);
    var (a, r) = (new IrLocal("a", _bytes), new IrLocalRef(new IrLocal("r", IrType.Object(rec))));
    var (g, h) = (new IrFieldLoad(r, first), new IrFieldLoad(r, second));
    var call = new IrCall("Next", IrType.I32, []);
    var assigning = new IrBlockValue(new IrBlock([new IrAssign(a, new IrNewArray(_bytes, I32(9)))]), I32(1));
    IrStmt Copy(IrExpr from, IrExpr to) => new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [from, to]));
    IrStmt Fill(IrExpr view, IrExpr value) => new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [view, value]));
    var statement = where switch {
      "bound" => Fill(View(g, call), new IrConst(IrType.U8, 7)),
      "value" => Fill(View(g), new IrConvert(IrType.U8, call)),
      "source" => Copy(View(g, call), View(h, new IrArrayLength(g))),
      "target" => Copy(View(g), Slice(View(h), call)),
      "array" => new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewToArray, _bytes, [View(g, call)])),
      "quiet" => Copy(View(g, new IrArrayLength(h)), View(h, I32(1))),
      "global and call" => Fill(View(new IrGlobalRef(new IrGlobal("G", _bytes, null)), call), new IrConst(IrType.U8, 7)),
      "variable and call" => Fill(View(new IrLocalRef(a), call), new IrConst(IrType.U8, 7)),
      _ => Fill(View(new IrLocalRef(a), assigning), new IrConst(IrType.U8, 7))
    };
    var run = PowerBasicViews.Run(Module(IrType.Void, [a, r.Local], statement));
    Assert.That(Nodes(run).OfType<IrDeclare>().Count(declare => declare is { Local.Type.IsArray: true, Initializer: IrLocalRef or IrFieldLoad or IrGlobalRef }), Is.EqualTo(held));
  }

  /// <summary>A global that a function of the module assigns is held as a field is.</summary>
  [Test]
  public void GlobalTheModuleAssigns_IsHeldBeforeACall() {
    var global = new IrGlobal("G", _bytes, null);
    var module = Module(IrType.Void, [], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [View(new IrGlobalRef(global), new IrCall("Next", IrType.I32, [])), new IrConst(IrType.U8, 7)])));
    var next = new IrFunction("Next", false, IrType.I32, [], [], new IrBlock([new IrGlobalAssign(global, new IrNewArray(_bytes, I32(1))), new IrReturn(I32(0))]));
    var run = PowerBasicViews.Run(module with { Functions = [.. module.Functions, next] });
    Assert.That(Nodes(run).OfType<IrDeclare>().Count(declare => declare is { Local.Type.IsArray: true, Initializer: IrGlobalRef }), Is.EqualTo(1));
  }

  /// <summary>PowerBASIC's names have no case, so a temporary keeps off a name of the function in any.</summary>
  [Test]
  public void TemporaryNames_KeepOffTheFunctionsOwn() {
    var (a, own, other) = (new IrLocal("a", _bytes), new IrLocal("pvstart0", IrType.I32), new IrLocal("PVLENGTH1", IrType.I32));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [a, own], [other], new IrBlock([
      new IrDeclare(other, I32(1)),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [View(new IrLocalRef(a), new IrLocalRef(own), new IrLocalRef(other)), new IrConst(IrType.U8, 7)]))]))]);
    var run = PowerBasicViews.Run(module).Functions[0];
    Assert.That(run.Parameters.Concat(run.Locals).Select(local => local.Name.ToUpperInvariant()), Is.Unique);
    Assert.That(IrVerifier.Verify(new IrModule("M", [run])), Is.Empty);
  }

}
