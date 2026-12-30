using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.StorageReferences.ReferenceModules;

namespace Polypiler.Tests.StorageReferences;

/// <summary>
/// The semantics of references to storage in the interpreter (#1997, ADR 0013 decision 1): a reference is
/// bound once to a place - a variable, an element, a field, a global, an element of a list - and every
/// read and write through it reaches that place, so two references to one place see each other's writes.
/// </summary>
[TestFixture]
public sealed class ReferenceSemanticsTests {

  private static object? Run(IrModule module, string function = "F") {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return IrInterpreter.Call(module, function, []);
  }

  private static readonly IrLocal _a = new("a", IrType.I32);

  private static readonly IrLocal _array = new("arr", IrType.Array(IrType.I32));

  private static IrStmt NewArray(int length) => new IrDeclare(_array, new IrNewArray(IrType.Array(IrType.I32), I32(length)));

  private static IrArrayLoad Element(long index) => new(new IrLocalRef(_array), I32(index));

  /// <summary>Test design: happy path, a reference to a local.</summary>
  [Test]
  public void ARefOfALocal_WritesTheLocal() {
    var module = Module(Entry("F", [_a], new IrDeclare(_a, I32(1)), Call("Inc", Ref(_a)), Call("Inc", Ref(_a)), new IrReturn(new IrLocalRef(_a))));
    Assert.That(Run(module), Is.EqualTo(3));
  }

  /// <summary>Test design: happy path, a reference to an element of an array.</summary>
  [Test]
  public void ARefOfAnElement_WritesTheElement() {
    var module = Module(Entry("F", [_array], NewArray(3), Call("Inc", Ref(Element(1))), Call("Inc", Ref(Element(1))),
      new IrReturn(Add(new IrBinary(IrBinaryOp.Multiply, Element(1), I32(10)), Element(0)))));
    Assert.That(Run(module), Is.EqualTo(20));
  }

  /// <summary>Test design: happy path, a reference to an element of a view writes the memory behind it (#3873); an index at its end traps where it is bound.</summary>
  [Test]
  public void ARefOfAnElementOfAView_WritesTheMemoryBehindIt() {
    var view = new IrLocal("view", IrType.Span(IrType.I32));
    IrStmt[] Made() => [NewArray(4), new IrDeclare(view, new IrIntrinsic(IrIntrinsicOp.ViewOf, view.Type, [new IrLocalRef(_array), I32(1), I32(2)]))];
    IrRef Of(int index) => Ref(new IrArrayLoad(new IrLocalRef(view), I32(index)));
    var module = Module(Entry("F", [_array, view], [.. Made(), Call("Both", Of(1), Ref(Element(2))), Call("Inc", Of(0)), new IrReturn(Add(new IrBinary(IrBinaryOp.Multiply, Element(2), I32(10)), Element(1)))]));
    Assert.That(Run(module), Is.EqualTo(111));

    var outside = Module(Entry("F", [_array, view], [.. Made(), Call("Ignore", Of(2)), new IrReturn(I32(0))]));
    Assert.That(() => Run(outside), Throws.TypeOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.IndexOutOfRange));
  }

  /// <summary>Test design: happy path, a reference to a global.</summary>
  [Test]
  public void ARefOfAGlobal_WritesTheGlobal() {
    var global = new IrGlobal("g", IrType.I32, I32(5));
    var module = Module(Entry("F", [], Call("Twice", Ref(new IrGlobalRef(global))), new IrReturn(new IrGlobalRef(global)))) with { Globals = [global] };
    Assert.That(Run(module), Is.EqualTo(7));
  }

  /// <summary>Test design: happy path, a reference to a field of a struct in a variable and to a field of an object.</summary>
  [Test]
  public void ARefOfAField_WritesTheFieldInItsHolder() {
    var field = new IrField("n", IrType.I32, false);
    var point = new IrStructType("P", [field]);
    var s = new IrLocal("s", IrType.Struct(point));
    var module = Module(Entry("F", [s],
      new IrDeclare(s, new IrStructNew(IrType.Struct(point), [I32(4)])),
      Call("Inc", Ref(new IrFieldLoad(new IrLocalRef(s), field))),
      new IrReturn(new IrFieldLoad(new IrLocalRef(s), field)))) with { Types = [point] };
    Assert.That(Run(module), Is.EqualTo(5));

    var (holder, made, constructor) = Holder();
    var o = new IrLocal("o", IrType.Object(holder));
    var objects = Module(constructor, Entry("F", [o],
      new IrDeclare(o, made),
      Call("Twice", Ref(new IrFieldLoad(new IrLocalRef(o), holder.Fields[0]))),
      new IrReturn(new IrFieldLoad(new IrLocalRef(o), holder.Fields[0])))) with { Types = [holder] };
    Assert.That(Run(objects), Is.EqualTo(2));
  }

  /// <summary>A class <c>H</c> of one field <c>n</c>, an expression that makes one, and its constructor.</summary>
  internal static (IrClassType Type, IrNew Made, IrFunction Constructor) Holder() {
    var holder = new IrClassType("H");
    holder.Define([new IrField("n", IrType.I32, false)]);
    var constructor = new IrConstructor("H.ctor");
    holder.DefineMembers([constructor], [], [], []);
    var self = new IrLocal("this", IrType.Object(holder));
    var body = new IrFunction("H.ctor", false, IrType.Void, [self], [], new IrBlock([new IrReturn(null)]));
    return (holder, new IrNew(IrType.Object(holder), constructor, []), body);
  }

  /// <summary>Test design: boundary, two references to one place passed to one call see each other's writes.</summary>
  [Test]
  public void TwoRefsOfOnePlace_SeeEachOthersWrites() {
    var module = Module(Entry("F", [_a], new IrDeclare(_a, I32(0)), Call("Both", Ref(_a), Ref(_a)), new IrReturn(new IrLocalRef(_a))));
    Assert.That(Run(module), Is.EqualTo(11));
  }

  /// <summary>Test design: equivalence, an <c>in</c> argument that is a place is a reference: a write of the place by another path during the call is seen.</summary>
  [Test]
  public void AnInArgument_IsAReferenceNotACopy() {
    var module = Module(Entry("F", [_a], new IrDeclare(_a, I32(1)), new IrReturn(new IrCall("Look", IrType.I32, [Ref(_a), Ref(_a)]))));
    Assert.That(Run(module), Is.EqualTo(11));

    // A value passed in is a variable of the call's own.
    var value = Module(Entry("F", [_a], new IrDeclare(_a, I32(1)), new IrReturn(new IrCall("Look", IrType.I32, [I32(7), Ref(_a)]))));
    Assert.That(Run(value), Is.EqualTo(7));
  }

  /// <summary>Test design: equivalence, <c>out</c>.</summary>
  [Test]
  public void AnOutParameter_IsWrittenByTheCall() {
    var half = new IrLocal("half", IrType.I32);
    var even = new IrLocal("even", IrType.Bool);
    var module = Module(Entry("F", [half, even],
      new IrDeclare(half, I32(0)),
      new IrDeclare(even, new IrCall("Half", IrType.Bool, [I32(9), Ref(half)])),
      new IrReturn(new IrConditional(new IrLocalRef(even), I32(-1), new IrLocalRef(half)))));
    Assert.That(Run(module), Is.EqualTo(4));
  }

  /// <summary>A reference passed on reaches the caller's place.</summary>
  [Test]
  public void ARefPassedOn_ReachesTheFirstPlace() {
    var module = Module(Entry("F", [_a], new IrDeclare(_a, I32(0)), Call("Twice", Ref(_a)), Call("Twice", Ref(_a)), new IrReturn(new IrLocalRef(_a))));
    Assert.That(Run(module), Is.EqualTo(4));
  }

  /// <summary>
  /// A reference local is bound once: the array and the index are evaluated when it is declared, so a later
  /// change of the index does not move it; a write through it is a write of the element.
  /// </summary>
  [Test]
  public void ARefLocal_IsBoundOnceAtItsDeclaration() {
    var i = new IrLocal("i", IrType.I32);
    var r = Reference("r", IrLocalMode.Ref);
    var module = Module(Entry("F", [_array, i, r],
      NewArray(3),
      new IrDeclare(i, I32(1)),
      new IrDeclare(r, Ref(new IrArrayLoad(new IrLocalRef(_array), new IrLocalRef(i)))),
      new IrAssign(i, I32(2)),
      new IrRefStore(r, I32(5)),
      Call("Inc", Forward(r)),
      new IrReturn(Add(new IrBinary(IrBinaryOp.Multiply, Element(1), I32(10)), Element(2)))));
    Assert.That(Run(module), Is.EqualTo(60));
  }

  /// <summary>A reference to a field of a struct variable reaches the struct the variable holds when it is accessed, also after the variable is assigned.</summary>
  [Test]
  public void ARefOfAStructField_ReachesTheVariablesCurrentStruct() {
    var field = new IrField("n", IrType.I32, false);
    var point = new IrStructType("P", [field]);
    var s = new IrLocal("s", IrType.Struct(point));
    var r = Reference("r", IrLocalMode.In);
    var module = Module(Entry("F", [s, r],
      new IrDeclare(s, new IrStructNew(IrType.Struct(point), [I32(4)])),
      new IrDeclare(r, Ref(new IrFieldLoad(new IrLocalRef(s), field))),
      new IrAssign(s, new IrStructNew(IrType.Struct(point), [I32(8)])),
      new IrReturn(new IrRefLoad(r)))) with { Types = [point] };
    Assert.That(Run(module), Is.EqualTo(8));
  }

  /// <summary>A field of a struct written through a reference to the struct is written in the place the reference names.</summary>
  [Test]
  public void AFieldStoreThroughARef_WritesTheReferencedStruct() {
    var field = new IrField("n", IrType.I32, false);
    var point = new IrStructType("P", [field]);
    var type = IrType.Struct(point);
    var p = Reference("p", IrLocalMode.Ref, type);
    var set = new IrFunction("Set", false, IrType.Void, [p], [], new IrBlock([new IrFieldStore(new IrRefLoad(p), field, I32(3)), new IrReturn(null)]));
    var s = new IrLocal("s", type);
    var module = Module(set, Entry("F", [s],
      new IrDeclare(s, new IrStructNew(type, [I32(1)])),
      Call("Set", Ref(s)),
      new IrReturn(new IrFieldLoad(new IrLocalRef(s), field)))) with { Types = [point] };
    Assert.That(Run(module), Is.EqualTo(3));
  }

  /// <summary>Test design: boundary, an element is checked when the reference is bound, also by a call that never touches it; on the last element it is not.</summary>
  [Test]
  public void ARefOfAMissingElement_TrapsWhenBound() {
    var outside = Module(Entry("F", [_array], NewArray(3), Call("Ignore", Ref(Element(3))), new IrReturn(I32(0))));
    Assert.That(() => Run(outside), Throws.TypeOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.IndexOutOfRange));

    var last = Module(Entry("F", [_array], NewArray(3), Call("Inc", Ref(Element(2))), new IrReturn(Element(2))));
    Assert.That(Run(last), Is.EqualTo(1));

    var none = Module(Entry("F", [_array], new IrDeclare(_array, new IrNull(IrType.Array(IrType.I32))), Call("Ignore", Ref(Element(0))), new IrReturn(I32(0))));
    Assert.That(() => Run(none), Throws.TypeOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.NullReference));
  }

  /// <summary>An element of a list: checked when bound and at every access, as the list may have shrunk in between; the trap is the list's own.</summary>
  [Test]
  public void ARefOfAListElement_IsCheckedAtEveryAccess() {
    var list = new IrLocal("list", IrType.List(IrType.I32));
    var r = Reference("r", IrLocalMode.Ref);
    IrExpr Count() => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(list)]);
    IrStmt Append(long value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), I32(value)]));
    IrExpr At(long index) => new IrCollection(IrCollectionOp.ListGet, IrType.I32, [new IrLocalRef(list), I32(index)]);
    var grown = Module(Entry("F", [list, r],
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), [])),
      Append(1), Append(2),
      new IrDeclare(r, Ref(At(1))),
      new IrRefStore(r, I32(9)),
      new IrReturn(Add(At(1), Count()))));
    Assert.That(Run(grown), Is.EqualTo(11));

    var shrunk = Module(Entry("F", [list, r],
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), [])),
      Append(1), Append(2),
      new IrDeclare(r, Ref(At(1))),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveAt, IrType.Void, [new IrLocalRef(list), I32(1)])),
      new IrReturn(new IrRefLoad(r))));
    Assert.That(() => Run(shrunk), Throws.TypeOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.ArgumentOutOfRange));

    var missing = Module(Entry("F", [list, r],
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), [])),
      new IrDeclare(r, Ref(At(0))),
      new IrReturn(I32(0))));
    Assert.That(() => Run(missing), Throws.TypeOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.ArgumentOutOfRange));
  }

  /// <summary>A function with a reference parameter called from outside the module takes a value, which it reads and writes as a variable of its own.</summary>
  [Test]
  public void AReferenceParameter_CalledFromOutside_TakesAValue() {
    var x = Reference("x", IrLocalMode.Ref);
    var bump = new IrFunction("Bump", true, IrType.I32, [x], [], new IrBlock([new IrRefStore(x, Add(new IrRefLoad(x), I32(1))), new IrReturn(new IrRefLoad(x))]));
    var module = new IrModule("M", [bump]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "Bump", [41]), Is.EqualTo(42));
  }

  /// <summary>The module format keeps the modes of the variables and the nodes of the references.</summary>
  [Test]
  public void TheModuleFormat_KeepsReferences() {
    var i = new IrLocal("i", IrType.I32);
    var r = Reference("r", IrLocalMode.Ref);
    var module = Module(Entry("F", [_array, i, r],
      NewArray(3),
      new IrDeclare(i, I32(1)),
      new IrDeclare(r, Ref(new IrArrayLoad(new IrLocalRef(_array), new IrLocalRef(i)))),
      new IrRefStore(r, I32(5)),
      Call("Twice", Forward(r)),
      new IrReturn(Element(1))));
    var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
    Assert.That(read.Functions.Select(function => function.Parameters.Select(parameter => parameter.Mode)), Is.EqualTo(module.Functions.Select(function => function.Parameters.Select(parameter => parameter.Mode))));
    Assert.That(read.Functions[^1].Locals[2].Mode, Is.EqualTo(IrLocalMode.Ref));
    Assert.That(Run(read), Is.EqualTo(7));
  }

}
