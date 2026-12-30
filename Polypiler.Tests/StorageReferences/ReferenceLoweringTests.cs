using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using static Polypiler.Tests.StorageReferences.ReferenceModules;

namespace Polypiler.Tests.StorageReferences;

/// <summary>
/// The lowerings of references (#1997, ADR 0013 decision 4), each checked against the interpreter on the
/// same module: the place form of the reference locals, and the accessor box of the reference parameters,
/// which leaves no reference. A module that traps traps the same way after either.
/// </summary>
[TestFixture]
public sealed class ReferenceLoweringTests {

  private static readonly IrLocal _a = new("a", IrType.I32);

  private static readonly IrLocal _b = new("b", IrType.I32);

  private static readonly IrLocal _i = new("i", IrType.I32);

  private static readonly IrLocal _array = new("arr", IrType.Array(IrType.I32));

  private static readonly IrLocal _list = new("list", IrType.List(IrType.I32));

  private static readonly IrField _n = new("n", IrType.I32, false);

  private static readonly IrStructType _point = new("P", [_n]);

  private static IrStmt NewArray(int length) => new IrDeclare(_array, new IrNewArray(IrType.Array(IrType.I32), I32(length)));

  private static IrArrayLoad Element(IrExpr index) => new(new IrLocalRef(_array), index);

  private static IrArrayLoad Element(long index) => Element(I32(index));

  private static IrExpr At(long index) => new IrCollection(IrCollectionOp.ListGet, IrType.I32, [new IrLocalRef(_list), I32(index)]);

  private static IEnumerable<IrStmt> List(params long[] values)
    => [new IrDeclare(_list, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), [])),
      .. values.Select(value => (IrStmt)new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(_list), I32(value)])))];

  private static IrModule Structs(params IrFunction[] functions) => Module(functions) with { Types = [_point] };

  private static IrType Point => IrType.Struct(_point);

  private static IrExpr NewPoint(long value) => new IrStructNew(Point, [I32(value)]);

  internal static IEnumerable<TestCaseData> Modules() {
    TestCaseData Case(string name, IrModule module) => new TestCaseData(module).SetName(name);

    yield return Case("ALocal", Module(Entry("F", [_a], new IrDeclare(_a, I32(1)), Call("Inc", Ref(_a)), Call("Twice", Ref(_a)), new IrReturn(new IrLocalRef(_a)))));
    yield return Case("AnElement", Module(Entry("F", [_array, _i], NewArray(3), new IrDeclare(_i, I32(1)), Call("Inc", Ref(Element(new IrLocalRef(_i)))), Call("Twice", Ref(Element(2))),
      new IrReturn(Add(new IrBinary(IrBinaryOp.Multiply, Element(1), I32(10)), Element(2))))));

    // An element of a view (#3873): of a variable, at a constant and at an index the call reads; of a view made in place; of a variable the call itself gives another view.
    var view = new IrLocal("view", IrType.Span(IrType.I32));
    IrExpr ViewFrom(long start) => new IrIntrinsic(IrIntrinsicOp.ViewOf, view.Type, [new IrLocalRef(_array), I32(start)]);
    IrStmt[] Viewed() => [NewArray(4), new IrDeclare(view, ViewFrom(1)), new IrDeclare(_i, I32(1))];
    IrRef Seen(IrExpr of, IrExpr index) => Ref(new IrArrayLoad(of, index));
    var digits = new IrReturn(Add(new IrBinary(IrBinaryOp.Multiply, Add(new IrBinary(IrBinaryOp.Multiply, Element(1), I32(100)), Element(2)), I32(100)), Element(3)));
    yield return Case("AnElementOfAView", Module(Entry("F", [_array, view, _i], [.. Viewed(), Call("Both", Seen(new IrLocalRef(view), I32(0)), Seen(new IrLocalRef(view), new IrLocalRef(_i))), digits])));
    yield return Case("OneElementOfAViewTwice", Module(Entry("F", [_array, view, _i], [.. Viewed(), Call("Both", Seen(new IrLocalRef(view), I32(1)), Seen(new IrLocalRef(view), new IrLocalRef(_i))), digits])));
    yield return Case("AnElementOfAViewMadeInPlace", Module(Entry("F", [_array, view, _i], [.. Viewed(), Call("Both", Seen(ViewFrom(2), new IrLocalRef(_i)), Seen(ViewFrom(1), I32(0))), digits])));
    yield return Case("AnElementOfAViewTheCallReplaces", Module(Entry("F", [_array, view, _i], [.. Viewed(), Call("Both", Seen(new IrLocalRef(view), I32(0)), Seen(new IrBind(view, ViewFrom(2)), I32(1))), digits])));
    yield return Case("AMissingElementOfAViewTraps", Module(Entry("F", [_array, view, _i], [.. Viewed(), Call("Ignore", Seen(new IrLocalRef(view), I32(3))), digits])));
    var spot = Reference("spot", IrLocalMode.Ref);
    yield return Case("AReferenceLocalOfAnElementOfAView", Module(Entry("F", [_array, view, _i, spot], [.. Viewed(), new IrDeclare(spot, Seen(new IrLocalRef(view), new IrLocalRef(_i))),
      new IrAssign(view, ViewFrom(2)), new IrAssign(_i, I32(0)), new IrRefStore(spot, I32(8)), Call("Inc", Forward(spot)), digits])));

    var global = new IrGlobal("g", IrType.I32, I32(5));
    yield return Case("AGlobal", Module(Entry("F", [], Call("Twice", Ref(new IrGlobalRef(global))), new IrReturn(new IrGlobalRef(global)))) with { Globals = [global] });
    var s = new IrLocal("s", Point);
    yield return Case("AFieldOfAStruct", Structs(Entry("F", [s], new IrDeclare(s, NewPoint(4)), Call("Inc", Ref(new IrFieldLoad(new IrLocalRef(s), _n))), new IrReturn(new IrFieldLoad(new IrLocalRef(s), _n)))));
    var (holder, made, constructor) = ReferenceSemanticsTests.Holder();
    var o = new IrLocal("o", IrType.Object(holder));
    yield return Case("AFieldOfAnObject", Module(constructor, Entry("F", [o], new IrDeclare(o, made), Call("Twice", Ref(new IrFieldLoad(new IrLocalRef(o), holder.Fields[0]))),
      new IrReturn(new IrFieldLoad(new IrLocalRef(o), holder.Fields[0])))) with { Types = [holder] });
    yield return Case("TwoReferencesOfOnePlace", Module(Entry("F", [_a], new IrDeclare(_a, I32(0)), Call("Both", Ref(_a), Ref(_a)), new IrReturn(new IrLocalRef(_a)))));
    yield return Case("InIsAReference", Module(Entry("F", [_a], new IrDeclare(_a, I32(1)), new IrReturn(new IrCall("Look", IrType.I32, [Ref(_a), Ref(_a)])))));
    yield return Case("InOfAValue", Module(Entry("F", [_a], new IrDeclare(_a, I32(1)),
      new IrReturn(Add(new IrCall("Look", IrType.I32, [I32(7), Ref(_a)]), new IrCall("Look", IrType.I32, [Add(new IrLocalRef(_a), I32(1)), Ref(_a)]))))));
    var half = new IrLocal("half", IrType.I32);
    var even = new IrLocal("even", IrType.Bool);
    yield return Case("Out", Module(Entry("F", [half, even], new IrDeclare(half, I32(0)), new IrDeclare(even, new IrCall("Half", IrType.Bool, [I32(9), Ref(half)])),
      new IrReturn(new IrConditional(new IrLocalRef(even), I32(-1), new IrLocalRef(half))))));

    // A reference local, bound once: a later change of the index does not move it.
    var r = Reference("r", IrLocalMode.Ref);
    yield return Case("AReferenceLocal", Module(Entry("F", [_array, _i, r], NewArray(3), new IrDeclare(_i, I32(1)),
      new IrDeclare(r, Ref(Element(new IrLocalRef(_i)))), new IrAssign(_i, I32(2)), new IrRefStore(r, Add(new IrRefLoad(r), I32(5))), Call("Inc", Forward(r)),
      new IrReturn(Add(new IrBinary(IrBinaryOp.Multiply, Element(1), I32(10)), Element(2))))));
    var q = Reference("q", IrLocalMode.Ref);
    yield return Case("AReferenceLocalOfAReferenceLocal", Module(Entry("F", [_a, r, q], new IrDeclare(_a, I32(2)), new IrDeclare(r, Ref(_a)), new IrDeclare(q, Forward(r)),
      new IrRefStore(q, I32(7)), new IrReturn(Add(new IrRefLoad(r), new IrLocalRef(_a))))));
    var read = Reference("read", IrLocalMode.In);
    yield return Case("AStructFieldReachesTheCurrentStruct", Structs(Entry("F", [s, read], new IrDeclare(s, NewPoint(4)), new IrDeclare(read, Ref(new IrFieldLoad(new IrLocalRef(s), _n))),
      new IrAssign(s, NewPoint(8)), new IrReturn(new IrRefLoad(read)))));

    // A field written through a reference to a struct: in the parameter, and through a box.
    var p = Reference("p", IrLocalMode.Ref, Point);
    var set = new IrFunction("Set", false, IrType.Void, [p], [], new IrBlock([new IrFieldStore(new IrRefLoad(p), _n, Add(new IrFieldLoad(new IrRefLoad(p), _n), I32(3))),
      Call("Inc", Ref(new IrFieldLoad(new IrRefLoad(p), _n))), new IrReturn(null)]));
    yield return Case("AFieldStoreThroughAParameter", Structs(set, Entry("F", [s], new IrDeclare(s, NewPoint(1)), Call("Set", Ref(s)), new IrReturn(new IrFieldLoad(new IrLocalRef(s), _n)))));
    var points = new IrLocal("points", IrType.Array(Point));
    var at = Reference("at", IrLocalMode.Ref, Point);
    yield return Case("AFieldStoreThroughAReferenceLocal", Structs(set, Entry("F", [points, at],
      new IrDeclare(points, new IrNewArray(IrType.Array(Point), I32(2))), new IrDeclare(at, Ref(new IrArrayLoad(new IrLocalRef(points), I32(1)))),
      new IrFieldStore(new IrRefLoad(at), _n, I32(4)), Call("Set", Forward(at)),
      new IrReturn(new IrFieldLoad(new IrArrayLoad(new IrLocalRef(points), I32(1)), _n)))));

    // A field of a struct in a struct, written through a parameter and through a reference local.
    var nested = new IrField("inner", Point, false);
    var outerType = new IrStructType("Q", [nested]);
    var qType = IrType.Struct(outerType);
    var qp = Reference("q", IrLocalMode.Ref, qType);
    var setInner = new IrFunction("SetInner", false, IrType.Void, [qp], [], new IrBlock([
      new IrFieldStore(new IrFieldLoad(new IrRefLoad(qp), nested), _n, Add(new IrFieldLoad(new IrFieldLoad(new IrRefLoad(qp), nested), _n), I32(6))), new IrReturn(null)]));
    var qs = new IrLocal("qs", IrType.List(qType));
    var qr = Reference("qr", IrLocalMode.Ref, qType);
    IrExpr FirstQ() => new IrCollection(IrCollectionOp.ListGet, qType, [new IrLocalRef(qs), I32(0)]);
    yield return Case("AFieldOfAStructInAStruct", Module(setInner, Entry("F", [qs, qr],
      new IrDeclare(qs, new IrCollection(IrCollectionOp.ListNew, IrType.List(qType), [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(qs), new IrStructNew(qType, [NewPoint(1)])])),
      new IrDeclare(qr, Ref(FirstQ())),
      new IrFieldStore(new IrFieldLoad(new IrRefLoad(qr), nested), _n, I32(30)),
      Call("SetInner", Forward(qr)),
      new IrReturn(new IrFieldLoad(new IrFieldLoad(FirstQ(), nested), _n)))) with { Types = [_point, outerType] });

    // References passed on: ref to in, in to in, ref to ref.
    var x = Reference("x", IrLocalMode.Ref);
    var y = Reference("y", IrLocalMode.In);
    var z = Reference("z", IrLocalMode.Ref);
    var mixed = new IrFunction("Mixed", false, IrType.I32, [x], [], new IrBlock([new IrReturn(new IrCall("Look", IrType.I32, [Forward(x), Forward(x)]))]));
    var passIn = new IrFunction("PassIn", false, IrType.I32, [y, z], [], new IrBlock([new IrReturn(new IrCall("Look", IrType.I32, [Forward(y), Forward(z)]))]));
    yield return Case("ReferencesPassedOn", Module(mixed, passIn, Entry("F", [_a, _b], new IrDeclare(_a, I32(1)), new IrDeclare(_b, I32(2)),
      new IrReturn(Add(new IrBinary(IrBinaryOp.Multiply, new IrCall("Mixed", IrType.I32, [Ref(_a)]), I32(100)), new IrCall("PassIn", IrType.I32, [Ref(_a), Ref(_a)]))))));

    // An element of a list, checked at every access; a struct in a list is written back.
    yield return Case("AListElement", Module(Entry("F", [_list, r], [.. List(1, 2), new IrDeclare(r, Ref(At(1))), new IrRefStore(r, I32(9)), Call("Twice", Ref(At(0))),
      new IrReturn(Add(At(1), At(0)))])));
    var structs = new IrLocal("structs", IrType.List(Point));
    yield return Case("AStructInAList", Structs(set, Entry("F", [structs], new IrDeclare(structs, new IrCollection(IrCollectionOp.ListNew, IrType.List(Point), [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(structs), NewPoint(5)])),
      Call("Inc", Ref(new IrFieldLoad(new IrCollection(IrCollectionOp.ListGet, Point, [new IrLocalRef(structs), I32(0)]), _n))),
      Call("Set", Ref(new IrCollection(IrCollectionOp.ListGet, Point, [new IrLocalRef(structs), I32(0)]))),
      new IrReturn(new IrFieldLoad(new IrCollection(IrCollectionOp.ListGet, Point, [new IrLocalRef(structs), I32(0)]), _n)))));

    // A reference local in a loop and in a lambda.
    yield return Case("AReferenceLocalInALoop", Module(Entry("F", [_array, _i, r], NewArray(3), new IrDeclare(_i, I32(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(_i), I32(3)), new IrBlock([
        new IrDeclare(r, Ref(Element(new IrLocalRef(_i)))), new IrRefStore(r, Add(new IrRefLoad(r), new IrLocalRef(_i))), new IrAssign(_i, Add(new IrLocalRef(_i), I32(1)))])),
      new IrReturn(Add(Element(2), Element(1))))));
    var inner = Reference("inner", IrLocalMode.Ref);
    var cell = new IrLocal("cell", IrType.I32);
    var lambda = new IrLambda(IrType.Function(IrType.I32), [], [], [cell, inner], new IrBlock([
      new IrDeclare(cell, I32(3)), new IrDeclare(inner, Ref(cell)), Call("Inc", Forward(inner)), new IrReturn(new IrRefLoad(inner))]));
    yield return Case("AReferenceLocalInALambda", Module(Entry("F", [], new IrReturn(new IrInvoke(IrType.I32, lambda, [])))));

    // In a block of its own, as the C# frontend makes one of every for (#3108), and in a block inside an expression.
    yield return Case("ACallInANestedBlock", Module(Entry("F", [_a, _i, r], new IrDeclare(_a, I32(1)), new IrBlock([new IrDeclare(_i, I32(0)),
      new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(_i), I32(3)), new IrBlock([new IrBlock([new IrDeclare(r, Ref(_a)), new IrRefStore(r, Add(new IrRefLoad(r), I32(10))), Call("Twice", Ref(_a))])]),
        new IrBlock([new IrAssign(_i, Add(new IrLocalRef(_i), I32(1)))]))]), new IrReturn(new IrLocalRef(_a)))));
    yield return Case("ACallInABlockValue", Module(Entry("F", [_a, _b], new IrDeclare(_a, I32(1)),
      new IrDeclare(_b, Add(new IrLocalRef(_a), new IrBlockValue(new IrBlock([Call("Inc", Ref(_a))]), new IrLocalRef(_a)))), new IrReturn(Add(new IrLocalRef(_b), new IrLocalRef(_a))))));

    // Traps: where the reference is bound, and at an access of a list element that is gone.
    yield return Case("AMissingElementTraps", Module(Entry("F", [_array], NewArray(3), Call("Ignore", Ref(Element(3))), new IrReturn(I32(0)))));
    yield return Case("ANullArrayTraps", Module(Entry("F", [_array], new IrDeclare(_array, new IrNull(IrType.Array(IrType.I32))), Call("Ignore", Ref(Element(0))), new IrReturn(I32(0)))));
    yield return Case("AMissingListElementTrapsWhenBound", Module(Entry("F", [_list, r], [.. List(), new IrDeclare(r, Ref(At(0))), new IrReturn(I32(0))])));
    yield return Case("AShrunkListTrapsAtAccess", Module(Entry("F", [_list, r], [.. List(1, 2), new IrDeclare(r, Ref(At(1))),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveAt, IrType.Void, [new IrLocalRef(_list), I32(1)])), new IrReturn(new IrRefLoad(r))])));
  }

  /// <summary>What a run of a module gives: its result, or the trap it ends with.</summary>
  private static object? Outcome(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    try {
      return IrInterpreter.Call(module, "F", []);
    } catch (IrTrapException trap) {
      return trap.Trap;
    }
  }

  /// <summary>Test design: the place form leaves no reference local and computes what the interpreter computes.</summary>
  [TestCaseSource(nameof(Modules))]
  public void ThePlaceForm_IsTheInterpretersSemantics(IrModule module) {
    var lowered = ReferenceLegalization.PlaceForm(module);
    Assert.That(lowered.Functions.SelectMany(function => function.Locals.Concat(IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Locals))).Any(local => local.IsReference), Is.False);
    Assert.That(Outcome(lowered), Is.EqualTo(Outcome(module)));
  }

  /// <summary>Test design: the accessors leave no reference and compute what the interpreter computes.</summary>
  [TestCaseSource(nameof(Modules))]
  public void TheAccessors_AreTheInterpretersSemantics(IrModule module) {
    var lowered = ReferenceLegalization.Accessors(module);
    Assert.That(HasReferences(lowered), Is.False);
    Assert.That(Outcome(lowered), Is.EqualTo(Outcome(module)));
  }

  /// <summary>A module without references is left as it is.</summary>
  [Test]
  public void AModuleWithoutReferences_IsLeftAlone() {
    var module = new IrModule("M", [Entry("F", [], new IrReturn(I32(1)))]);
    Assert.That(ReferenceLegalization.PlaceForm(module), Is.SameAs(module));
    Assert.That(ReferenceLegalization.Accessors(module), Is.SameAs(module));
    var r = Reference("r", IrLocalMode.Ref);
    var local = new IrModule("M", [Entry("F", [_a, r], new IrDeclare(_a, I32(1)), new IrDeclare(r, Ref(_a)), new IrRefStore(r, I32(2)), new IrReturn(new IrLocalRef(_a)))]);
    Assert.That(ReferenceLegalization.Accessors(local).Types, Is.Empty);
    Assert.That(Outcome(ReferenceLegalization.Accessors(local)), Is.EqualTo(2));
    Assert.That(() => ReferenceLegalization.PlaceForm(null!), Throws.ArgumentNullException);
  }

  /// <summary>A box type takes a name no type of the module has, and one box serves every reference of a type.</summary>
  [Test]
  public void TheBoxes_TakeFreeNames() {
    var taken = new IrStructType("Reference", [new IrField("x", IrType.I32, false)]);
    var module = Module(Entry("F", [_a], new IrDeclare(_a, I32(0)), Call("Both", Ref(_a), Ref(_a)), Call("Inc", Ref(_a)), new IrReturn(new IrLocalRef(_a)))) with { Types = [taken] };
    var lowered = ReferenceLegalization.Accessors(module);
    Assert.That(lowered.Types.Select(type => type.Name), Is.EqualTo(new[] { "Reference", "Reference1" }));
    Assert.That(Outcome(lowered), Is.EqualTo(11 + 1));
  }

}
