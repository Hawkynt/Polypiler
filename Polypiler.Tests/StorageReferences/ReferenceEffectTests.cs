using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.StorageReferences.ReferenceModules;

namespace Polypiler.Tests.StorageReferences;

/// <summary>
/// The effects of references (#1997, ADR 0013 decision 3): a function reads and writes the place of a
/// parameter passed by reference as a <see cref="IrPlaceKind.Referent"/>, which may be any place of the
/// program; a call puts the places of its arguments in its stead, so the effect query reports the write
/// to the referenced place - a variable of the caller included.
/// </summary>
[TestFixture]
public sealed class ReferenceEffectTests {

  private static readonly IrLocal _a = new("a", IrType.I32);

  private static readonly IrLocal _array = new("arr", IrType.Array(IrType.I32));

  private static IrPlace Referent(string name) => new(IrPlaceKind.Referent, name);

  private static IrPlace Elements => new(IrPlaceKind.Elements, IrType.I32.ToString());

  /// <summary>A function writes and reads the place of its reference parameter, and one that passes it on does as well.</summary>
  [Test]
  public void AFunction_WritesThePlaceOfItsReferenceParameter() {
    var module = Module();
    var inc = IrEffectQuery.Of(module, "Inc");
    Assert.That(inc.Writes, Is.EquivalentTo(new[] { Referent("x") }));
    Assert.That(inc.Reads, Is.EquivalentTo(new[] { Referent("x") }));
    Assert.That(inc.ToString(), Is.EqualTo("writes reading x writing x"));
    Assert.That(IrEffectQuery.Of(module, "Twice").Writes, Is.EquivalentTo(new[] { Referent("x") }));
    Assert.That(IrEffectQuery.Of(module, "Look").Writes, Is.EquivalentTo(new[] { Referent("y") }));
    Assert.That(IrEffectQuery.Of(module, "Look").Reads, Is.EquivalentTo(new[] { Referent("x"), Referent("y") }));
    Assert.That(IrEffectQuery.Of(module, "Ignore").IsPure, Is.True);
  }

  /// <summary>Test design: the effect query reports the write to the referenced place - a global, the elements of an array type, a field.</summary>
  [Test]
  public void ACall_WritesThePlaceItPasses() {
    var global = new IrGlobal("g", IrType.I32, I32(0));
    var byGlobal = Module(Entry("F", [], Call("Twice", Ref(new IrGlobalRef(global))), new IrReturn(I32(0)))) with { Globals = [global] };
    Assert.That(IrEffectQuery.Of(byGlobal, "F").Writes, Is.EquivalentTo(new[] { new IrPlace(IrPlaceKind.Global, "g") }));

    var byElement = Module(Entry("F", [_array], new IrDeclare(_array, new IrNewArray(IrType.Array(IrType.I32), I32(2))),
      Call("Inc", Ref(new IrArrayLoad(new IrLocalRef(_array), I32(1)))), new IrReturn(I32(0))));
    var element = IrEffectQuery.Of(byElement, "F");
    Assert.That(element.Writes, Is.EquivalentTo(new[] { Elements }));
    Assert.That(element.MayTrap, Is.True);

    var view = new IrLocal("view", IrType.Span(IrType.I32));
    var bySpan = Module(Entry("F", [view], new IrDeclare(view, new IrIntrinsic(IrIntrinsicOp.ViewOf, view.Type, [new IrNewArray(IrType.Array(IrType.I32), I32(2))])),
      Call("Inc", Ref(new IrArrayLoad(new IrLocalRef(view), I32(1)))), new IrReturn(I32(0))));
    Assert.That(IrEffectQuery.Of(bySpan, "F").Writes, Is.EquivalentTo(new[] { Elements }));

    var (holder, made, constructor) = ReferenceSemanticsTests.Holder();
    var o = new IrLocal("o", IrType.Object(holder));
    var byField = Module(constructor, Entry("F", [o], new IrDeclare(o, made), Call("Inc", Ref(new IrFieldLoad(new IrLocalRef(o), holder.Fields[0]))), new IrReturn(I32(0)))) with { Types = [holder] };
    Assert.That(IrEffectQuery.Of(byField, "F").Writes, Is.EquivalentTo(new[] { new IrPlace(IrPlaceKind.Field, "n") }));
  }

  /// <summary>Test design: a call that passes a variable of its caller writes that variable where the call stands; the summary of the caller, of its own variables, does not name it.</summary>
  [Test]
  public void ACall_WritesTheCallersVariable() {
    var call = new IrCall("Inc", IrType.Void, [Ref(_a)]);
    var module = Module(Entry("F", [_a], new IrDeclare(_a, I32(0)), new IrExprStmt(call), new IrReturn(new IrLocalRef(_a))));
    var table = IrEffectQuery.Of(module);
    Assert.That(table.Expression(call).Writes, Is.EquivalentTo(new[] { new IrPlace(IrPlaceKind.Local, "a") }));
    Assert.That(table.Node(call).Reads, Is.EquivalentTo(new[] { new IrPlace(IrPlaceKind.Local, "a") }));
    Assert.That(table.Function("F").WritesAnything, Is.False);
    Assert.That(table.IsRemovable(call), Is.False);
  }

  /// <summary>Test design: equivalence, a field of a struct variable passed by reference is part of the variable; a call of a function the module lacks binds nothing.</summary>
  [Test]
  public void ACall_WritesTheVariableOfAStructField() {
    var field = new IrField("n", IrType.I32, false);
    var point = new IrStructType("P", [field]);
    var s = new IrLocal("s", IrType.Struct(point));
    var call = new IrCall("Inc", IrType.Void, [Ref(new IrFieldLoad(new IrLocalRef(s), field))]);
    var module = Module(Entry("F", [s], new IrDeclare(s, new IrStructNew(IrType.Struct(point), [I32(4)])), new IrExprStmt(call), new IrReturn(I32(0)))) with { Types = [point] };
    Assert.That(IrEffectQuery.Of(module).Expression(call).Writes, Is.EquivalentTo(new[] { new IrPlace(IrPlaceKind.Local, "s") }));

    var missing = new IrCall("Missing", IrType.Void, [Ref(_a)]);
    var unknown = Module(Entry("F", [_a], new IrDeclare(_a, I32(0)), new IrExprStmt(missing), new IrReturn(I32(0))));
    Assert.That(IrEffectQuery.Of(unknown).Expression(missing).WritesEverything, Is.True);
  }

  /// <summary>
  /// Test design: equivalence, a callee that writes its reference and a global besides, behind a parameter
  /// passed by value: the call writes the caller's variable and the global; a function that only reads
  /// what it is passed <c>in</c>, called with values alone, reads nothing of its caller.
  /// </summary>
  [Test]
  public void ACall_PutsItsPlacesBesideTheCalleesOwn() {
    var global = new IrGlobal("count", IrType.I32, I32(0));
    var k = new IrLocal("k", IrType.I32);
    var x = Reference("x", IrLocalMode.Ref);
    var bump = new IrFunction("Bump", false, IrType.Void, [k, x], [], new IrBlock([
      new IrRefStore(x, Add(new IrRefLoad(x), new IrLocalRef(k))),
      new IrGlobalAssign(global, Add(new IrGlobalRef(global), I32(1))),
      new IrReturn(null)]));
    var call = new IrCall("Bump", IrType.Void, [I32(2), Ref(_a)]);
    var module = Module(bump, Entry("F", [_a], new IrDeclare(_a, I32(0)), new IrExprStmt(call), new IrReturn(new IrLocalRef(_a)))) with { Globals = [global] };
    var table = IrEffectQuery.Of(module);
    Assert.That(table.Expression(call).Writes, Is.EquivalentTo(new[] { new IrPlace(IrPlaceKind.Local, "a"), new IrPlace(IrPlaceKind.Global, "count") }));
    Assert.That(table.Function("F").Writes, Is.EquivalentTo(new[] { new IrPlace(IrPlaceKind.Global, "count") }));

    var y = Reference("y", IrLocalMode.In);
    var read = new IrFunction("Read", false, IrType.I32, [y], [], new IrBlock([new IrReturn(new IrRefLoad(y))]));
    var values = Module(read, Entry("F", [], new IrReturn(new IrCall("Read", IrType.I32, [I32(5)]))));
    Assert.That(IrEffectQuery.Of(values, "F").IsPure, Is.True);
  }

  /// <summary>A value passed <c>in</c> is a variable of the call's own: the call touches no place of the caller for it.</summary>
  [Test]
  public void AValuePassedIn_IsNoPlaceOfTheCaller() {
    var global = new IrGlobal("g", IrType.I32, I32(0));
    var module = Module(Entry("F", [], new IrReturn(new IrCall("Look", IrType.I32, [I32(7), Ref(new IrGlobalRef(global))])))) with { Globals = [global] };
    var effects = IrEffectQuery.Of(module, "F");
    Assert.That(effects.Reads, Is.EquivalentTo(new[] { new IrPlace(IrPlaceKind.Global, "g") }));
    Assert.That(effects.Writes, Is.EquivalentTo(new[] { new IrPlace(IrPlaceKind.Global, "g") }));
  }

  /// <summary>A reference local is its place: a write through it writes the place of its initializer.</summary>
  [Test]
  public void AReferenceLocal_WritesItsPlace() {
    var r = Reference("r", IrLocalMode.Ref);
    var module = Module(Entry("F", [_array, r],
      new IrDeclare(_array, new IrNewArray(IrType.Array(IrType.I32), I32(2))),
      new IrDeclare(r, Ref(new IrArrayLoad(new IrLocalRef(_array), I32(0)))),
      new IrRefStore(r, I32(3)),
      Call("Inc", Forward(r)),
      new IrReturn(new IrRefLoad(r))));
    var effects = IrEffectQuery.Of(module, "F");
    Assert.That(effects.Writes, Is.EquivalentTo(new[] { Elements }));
    Assert.That(effects.Reads, Is.EquivalentTo(new[] { Elements }));
  }

  /// <summary>A reference to an element of a list is the worst case, as every collection is.</summary>
  [Test]
  public void AReferenceToAListElement_IsTheWorstCase() {
    var list = new IrLocal("list", IrType.List(IrType.I32));
    var module = Module(Entry("F", [list],
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), [])),
      Call("Inc", Ref(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [new IrLocalRef(list), I32(0)]))),
      new IrReturn(I32(0))));
    Assert.That(IrEffectQuery.Of(module, "F").WritesEverything, Is.True);
  }

  /// <summary>Test design: boundary, the place of a reference parameter may be any storage: it overlaps every place of the program, never a resource.</summary>
  [Test]
  public void TheReferent_OverlapsEveryPlaceOfTheProgram() {
    var inc = IrEffectQuery.Of(Module(), "Inc");
    var global = IrEffects.None with { Reads = new System.Collections.Generic.HashSet<IrPlace> { new(IrPlaceKind.Global, "g") } };
    var elements = IrEffects.None with { Writes = new System.Collections.Generic.HashSet<IrPlace> { Elements } };
    Assert.That(inc.Commutes(global), Is.False);
    Assert.That(inc.Commutes(elements), Is.False);
    Assert.That(inc.Commutes(IrEffects.None with { Writes = new System.Collections.Generic.HashSet<IrPlace> { Referent("y") } }), Is.False);
    Assert.That(inc.Commutes(IrHostEffects.ConsoleOutput), Is.True);
  }

  /// <summary>Neither a binding nor a read through a reference is free of effects: no rule moves, merges or drops either.</summary>
  [Test]
  public void ReferenceNodes_AreNotSideEffectFree() {
    var r = Reference("r", IrLocalMode.Ref);
    Assert.That(IrPurity.IsSideEffectFreeNode(new IrRefLoad(r)), Is.False);
    Assert.That(IrPurity.IsSideEffectFreeNode(Ref(_a)), Is.False);
    Assert.That(IrPurity.Operands(Ref(new IrArrayLoad(new IrLocalRef(_array), I32(1)))), Has.Count.EqualTo(1));
    Assert.That(IrTree.Operands(Ref(_a)), Is.EqualTo(new[] { new IrLocalRef(_a) }));
    Assert.That(IrReferences.Passed(new IrCall("Both", IrType.Void, [Ref(_a), Forward(r)])).ToList(), Is.EqualTo(new[] { _a, r }));
  }

}
