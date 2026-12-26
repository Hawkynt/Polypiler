using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Interfaces in Go (#3628): the declaration, the names both sides share, the object behind a value and the tests
/// and casts. <c>be-go-interfaces.feature</c> compares what the package computes with .NET.
/// </summary>
[TestFixture]
public sealed class InterfaceTests {

  private const string Types = "public interface I { int M(); } public interface J : I { int N(int x); } public interface K { } public sealed class A : I { public int M() => 1; } "
    + "public class B : J { public int X; public int M() => 2; public virtual int N(int x) => x; } public sealed class C : B, K { public override int N(int x) => -x; } public sealed class D { public int X; } public abstract class None : I { public int M() => 3; } ";

  private static string Emit(string body, string? profile = null) => GoIr.Emit(PrototypeFixture.Import("S.cs", $"{Types}public static class S {{ static A MakeA() => new A(); static B MakeB() => new C(); static int Count(int x) => x + 1; {body} }}"), profile);

  private static string Of(string source) => GoIr.Emit(PrototypeFixture.Import("S.cs", source));

  /// <summary>The number of times a text is in another.</summary>
  private static int Times(string text, string part) => text.Split(part).Length - 1;

  [Test]
  public void AnInterface_IsOneOfGo_WithThoseItExtendsEmbedded() {
    var text = Emit("public static int F(I i) => i.M();");
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("type I interface {\n\tM() int32\n}"));
      Assert.That(text, Does.Contain("type J interface {\n\tI\n\tN(x int32) int32\n}"));
      Assert.That(text, Does.Contain("type K interface{}"));
      Assert.That(text, Does.Contain("func F(i I) int32 {\n\treturn i.M()\n}"));
      Assert.That(Times(text, ") M() int32"), Is.EqualTo(3), "a body for each class, none for the signature");
    });
  }

  [Test]
  public void AnObject_StandsAsItself_AndAReferenceThatMayBeNil_GoesThroughAFunction() {
    var text = Emit("static I Known() => new A(); static I Whole() { var b = MakeB(); return b; } static I Made() { var b = new B(); return b; } static I Exact() => new B(); static I None() => null; static I Same(J j) => j; "
      + "public static int F(J j) { I a = MakeA(); I b = Same(j); return a.M() + Known().M() + Whole().M() + Made().M() + Exact().M() + None().M() + b.M(); }");
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("func known() I {\n\treturn NewA()\n}"));
      Assert.That(text, Does.Contain("func exact() I {\n\treturn NewB()\n}"));
      Assert.That(text, Does.Contain("func none() I {\n\treturn nil\n}"));
      Assert.That(text, Does.Contain("func same(j J) I {\n\treturn j\n}"));
      Assert.That(text, Does.Contain("b := NewB()\n\treturn b.Object().(I)\n"), "of what class the object of a variable is, is not known");
      Assert.That(text, Does.Contain("return plyBAsI(b)\n").And.Contain("func plyBAsI(o *B) I {\n\tif o == nil {\n\t\treturn nil\n\t}\n\treturn o.Object().(I)\n}"));
      Assert.That(text, Does.Contain("a := plyAAsI(makeA())\n").And.Contain("func plyAAsI(o *A) I {\n\tif o == nil {\n\t\treturn nil\n\t}\n\treturn o\n}"));
      Assert.That(text, Does.Contain("b := same(j)\n"));
    });
  }

  [Test]
  public void ALocal_IsDeclaredWithTheInterface_WhereItsValueHasAnotherType() {
    var text = Emit("public static int F(J j) { I a = new A(); I b = j; I c = (I)j; var d = j as I; J e = null; I f = null; if (a == b) f = j; return f == e || c == d ? 1 : 0; }");
    Assert.That(text, Does.Contain("var a I = NewA()\n").And.Contain("var b I = j\n").And.Contain("var c I = j\n").And.Contain("var d I = j\n").And.Contain("var e J\n").And.Contain("var f I\n"));
  }

  [Test]
  public void TestsAndCasts_AskForTheClassOfTheObject() {
    var text = Emit("public static int F(I i, B b) => (i is A ? 1 : 0) + (i is B ? 2 : 0) + (i is J ? 4 : 0) + (i is K ? 8 : 0) + (b is K ? 16 : 0) + (i is None ? 32 : 0); public static A G(I i) => (A)i; public static J H(I i) => i as J; public static bool Static(J j) => j is I;");
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("func plyIAsA(o I) *A {\n\td, _ := o.(*A)\n\treturn d\n}"));
      Assert.That(text, Does.Contain("func plyIAsB(o I) *B {\n\tswitch d := o.(type) {\n\tcase *B:\n\t\treturn d\n\tcase *C:\n\t\treturn &d.B\n\t}\n\treturn nil\n}"));
      Assert.That(text, Does.Contain("func plyIAsJ(o I) J {\n\tswitch d := o.(type) {\n\tcase *B, *C:\n\t\treturn d.(J)\n\t}\n\treturn nil\n}"));
      Assert.That(text, Does.Contain("func plyIAsK(o I) K {\n\tswitch d := o.(type) {\n\tcase *C:\n\t\treturn d\n\t}\n\treturn nil\n}"));
      Assert.That(text, Does.Contain("func plyBAsK(o *B) K {\n\tif o == nil {\n\t\treturn nil\n\t}\n\tswitch d := o.Object().(type) {\n\tcase *C:\n\t\treturn d\n\t}\n\treturn nil\n}"));
      Assert.That(text, Does.Contain("func plyIAsNone(o I) *None {\n\treturn nil\n}"), "no object is one");
      Assert.That(text, Does.Contain("func plyIToA(o I) *A {\n\td := plyIAsA(o)\n\tif d == nil && o != nil {\n\t\tpanic(\"invalid cast\")\n\t}\n\treturn d\n}"));
      Assert.That(text, Does.Contain("func Static(j J) bool {\n\treturn j != nil\n}"));
    });
  }

  [Test]
  public void AReceiver_IsCheckedInFrontOfArgumentsThatCall_AndBehindTheValueOfASetter() {
    var text = Of("public interface P { int V { get; set; } int M(int x); } public sealed class Q : P { public int V { get { return 1; } set { } } public int M(int x) => x; } public static class S { static P Make() => new Q(); static int Count(int x) => x + 1; "
      + "public static int F(P p, int x) { p.V = Count(x); Make().V = Count(x); p.V = x; return p.M(Count(x)) + p.M(x); } public static int Known(int x) => new Q().M(Count(x)); }");
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("t := count(x)\n\tp.SetV(t)\n"));
      Assert.That(text, Does.Match(@"var (t\d) P = make_\(\)\n\t(t\d) := count\(x\)\n\t\1\.SetV\(\2\)\n"));
      Assert.That(text, Does.Contain("p.SetV(x)\n").And.Contain("plyNotNilP(p).M(count(x)) + p.M(x)"));
      Assert.That(text, Does.Contain("func plyNotNilP(o P) P {\n\t_ = o.M\n\treturn o\n}"));
    });
  }

  [Test]
  public void AMethod_HasOneNameInTheInterfaceAndItsClasses() {
    var text = Of("public interface I { int Get(int x); int Get(int x, int y); int Value { get; } byte ReadByte(); } public interface L { int value(); } public interface N : I, L { } "
      + "public sealed class A : I { public int GetX; public int Get(int x, int y) => 1; public int Get(int x) => 2; public int Value => 3; public byte ReadByte() => 4; public int value() => 5; } "
      + "public sealed class B : N { int I.Get(int x) => 6; public int Get(int x) => 7; public int Get(int x, int y) => 8; public int Value => 9; public byte ReadByte() => 10; public int value() => 11; } "
      + "public static class S { public static int F(I i, N n) => i.Get(1) + i.Get(1, 2) + i.Value + i.ReadByte() + n.value(); }");
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("type I interface {\n\tGet(x int32) int32\n\tGet2(x, y int32) int32\n\tValueProperty() int32\n\tReadByte_() uint8\n}"));
      Assert.That(text, Does.Contain("type L interface {\n\tValue() int32\n}"));
      Assert.That(text, Does.Contain("func (a *A) Get(x int32) int32 {\n\treturn 2").And.Contain("func (a *A) Get2(x, y int32) int32 {\n\treturn 1"));
      Assert.That(text, Does.Contain("func (a *A) ValueProperty() int32 {\n\treturn 3").And.Contain("func (a *A) Value() int32 {\n\treturn 5"));
      Assert.That(text, Does.Contain("func (b *B) Get(x int32) int32 {\n\treturn 6").And.Contain("func (b *B) Get3(x int32) int32 {\n\treturn 7"));
      Assert.That(text, Does.Contain("i.Get(1) + i.Get2(1, 2) + i.ValueProperty() + int32(i.ReadByte_()) + n.Value()"));
    });
  }

  /// <summary>One method that implements a method of two interfaces makes them one name, whatever the interfaces name first.</summary>
  [Test]
  public void InterfacesAClassJoins_ShareTheirNames() {
    var text = Of("public interface I { int M(); } public interface J { int M(); int M(int x); } public abstract class E : I, J { public abstract int M(); public int M(int x) => x; } public class A : E { public override int M() => 1; } "
      + "public static class S { public static int F(I i, J j) => i.M() + j.M() + j.M(3); }");
    Assert.That(text, Does.Contain("type I interface {\n\tM() int32\n}").And.Contain("type J interface {\n\tM() int32\n\tM2(x int32) int32\n}"));
    Assert.That(text, Does.Contain("func (e *E) M() int32 {\n\treturn e.self.m()\n}").And.Contain("func (a *A) m() int32").And.Contain("func (e *E) M2(x int32) int32"));
  }

  [Test]
  public void TwoMethodsOfAHierarchyForOne_AreRefused()
    => Assert.That(GoIr.Problems(GoInterfaceCases.Twice()), Has.Some.Contains("PLY2150: type 'Square'").And.Some.Contains("implements the method 'Show' of an interface"));

  /// <summary>A string or an array that may be <c>null</c> on one side of an interface is one on both.</summary>
  [Test]
  public void AParameterThatMayBeNull_IsAPointerOnBothSides() {
    var contract = new IrInterfaceType("I");
    var shown = new IrMethod("Tell", "I.Tell", false) { Dispatch = IrDispatch.Abstract };
    contract.DefineMembers([shown], [], []);
    var type = new IrClassType("A");
    type.Inherit(null, [contract]);
    type.Define([]);
    var told = new IrMethod("Tell", "A.Tell", false) { Implements = [shown] };
    type.DefineMembers([], [told], [], []);
    IrLocal Text() => new("s", IrType.String);
    var (self, text, other) = (new IrLocal("this", IrType.Object(type)), Text(), new IrLocal("i", IrType.Object(contract)));
    var emitted = GoIr.Emit(new IrModule("M", [
      new IrFunction("I.Tell", false, IrType.String, [new IrLocal("this", IrType.Object(contract)), Text()], [], new IrBlock([])),
      new IrFunction("A.Tell", false, IrType.String, [self, text], [], new IrBlock([new IrReturn(GoIr.R(text))])),
      GoIr.Function("f", IrType.Bool, [other], new IrReturn(new IrIsNull(new IrMethodCall(IrType.String, shown, GoIr.R(other), [new IrNull(IrType.String)]) { Kind = IrMethodCallKind.Interface })))
    ]) { Types = [contract, type] });
    Assert.That(emitted, Does.Contain("Tell(s *string) *string\n}").And.Contain("func (a *A) Tell(s *string) *string {").And.Contain("return i.Tell(nil) == nil"));
  }

  [Test]
  public void Identity_IsThatOfTheObjects() {
    var text = Emit("public static bool F(I i, J j, B b, A a) => i == j && i == b && a != i; public static bool Same(K a) { K b = new C(); return a == b; }");
    Assert.That(text, Does.Contain("return i == j && i == plyBAsI(b) && plyAAsI(a) != i\n"));
    // C# compares two of these as objects, which the frontend does not import.
    var module = PrototypeFixture.Import("S.cs", $"{Types}public static class S {{ public static bool G(A a) => a == null; }}");
    IrType Named(string name) => module.Types.Single(type => type.Name == name) is IrInterfaceType contract ? IrType.Object(contract) : IrType.Object((IrClassType)module.Types.Single(type => type.Name == name));
    IrModule Comparing(string left, string right) {
      var (a, b) = (new IrLocal("a", Named(left)), new IrLocal("b", Named(right)));
      return module with { Functions = [.. module.Functions, GoIr.Function("same", IrType.Bool, [a, b], new IrReturn(new IrReferenceEquals(GoIr.R(a), GoIr.R(b))))] };
    }

    Assert.That(GoIr.Emit(Comparing("J", "K")), Does.Contain("return any(a) == b\n"));
    Assert.That(GoIr.Problems(Comparing("K", "B")), Has.Some.Contains("PLY2151: operation 'identity of K and B'"));
  }

  [Test]
  public void ASearch_ConvertsWhatIsSought_WhereGoWouldInferAnotherElement() {
    const string body = "public static int F(System.Collections.Generic.List<I> l, J j, I i) { var a = new A(); l.Insert(0, a); l.Insert(0, i); return l.IndexOf(a) + l.IndexOf(j) + l.IndexOf(i) + l.IndexOf(MakeA()); }";
    var text = Emit(body);
    Assert.That(text, Does.Contain("slices.Insert(*l, 0, I(a))").And.Contain("slices.Insert(*l, 0, i)").And.Contain("slices.Index(*l, I(a))").And.Contain("slices.Index(*l, I(j))").And.Contain("slices.Index(*l, i)").And.Contain("slices.Index(*l, plyAAsI("));
    Assert.That(Emit(body, "go1.18"), Does.Not.Contain("slices."));
  }

  /// <summary>An interface may hold a record, which an equality by value compares by its fields and Go's <c>==</c> does not.</summary>
  [Test]
  public void AnEqualityByValue_OverAnInterfaceARecordImplements_IsRefused() {
    var (shown, free) = (new IrInterfaceType("IShown"), new IrInterfaceType("IFree"));
    shown.DefineMembers([], [], []);
    free.DefineMembers([], [], []);
    var record = new IrClassType("Shown") { IsRecord = true };
    record.Inherit(null, [shown]);
    record.Define([]);
    record.DefineMembers([], [], [], []);
    IrModule Comparing(IrInterfaceType held) {
      var module = GoRecordCases.Comparing(IrType.Object(held));
      return module with { Types = [shown, free, record, .. module.Types] };
    }

    Assert.That(GoIr.Problems(Comparing(shown)), Has.Some.Contains("StructEquals of the field 'Value'"));
    Assert.That(GoIr.Emit(Comparing(free)), Does.Contain("*a == *b"));
  }

  [TestCase("i.M()", true)]
  [TestCase("i.N(l)", false)]
  public void ACheckedLoop_FollowsTheBodiesBehindAnInterface(string called, bool ranged) {
    var module = PrototypeFixture.Import("S.cs", "public interface I { int M(); int N(System.Collections.Generic.List<int> l); } public class A : I { public virtual int M() => 1; public int N(System.Collections.Generic.List<int> l) { l.Add(1); return 1; } } public class B : A { public override int M() => 2; } "
      + $"public static class S {{ public static int F(System.Collections.Generic.List<int> l, I i) {{ var sum = 0; foreach (var x in l) sum += x + {called}; return sum; }} }}");
    if (ranged)
      Assert.That(GoIr.Emit(module), Does.Contain("for _, x := range *l {\n\t\tsum += x + i.M()\n\t}"));
    else
      Assert.That(GoIr.Problems(module), Has.Some.Contains(GoEmitter.ControlUnsupported));
  }

  /// <summary>Of an interface no class implements nothing is known: a loop is refused beside a call through it.</summary>
  [Test]
  public void ACheckedLoop_BesideAnInterfaceNothingImplements_IsRefused() {
    var module = PrototypeFixture.Import("S.cs", "public interface I { int M(); } public static class S { public static int F(System.Collections.Generic.List<int> l, I i) { var sum = 0; foreach (var x in l) sum += x + i.M(); return sum; } }");
    Assert.That(GoIr.Problems(module), Has.Some.Contains(GoEmitter.ControlUnsupported));
  }

  /// <summary>An exception of the module keeps its class behind an <c>error</c>, so an interface it implements is found there.</summary>
  [Test]
  public void AnExceptionThatImplementsAnInterface_IsFoundBehindAnError() {
    var text = Of("public interface ICoded { int Code { get; } } public sealed class Coded : System.Exception, ICoded { public Coded(string m) : base(m) { } public int Code => 4; } "
      + "public static class S { public static int F(System.Exception e) { var c = e as ICoded; return c == null ? 0 : c.Code; } }");
    Assert.That(text, Does.Contain("func plyErrorAsICoded(o error) ICoded {\n\tswitch d := o.(type) {\n\tcase *Coded:\n\t\treturn d\n\t}\n\treturn nil\n}"));
    Assert.That(GoIr.Problems(PrototypeFixture.Import("S.cs", "public interface ICoded { int Code { get; } } public static class S { public static bool F(ICoded c) => c is System.Exception; }")), Has.Some.Contains("PLY2151: operation 'TypeTest'"));
  }

  /// <summary>What the IR allows and the C# frontend writes with a cast or not at all.</summary>
  [Test]
  public void ACallOnAClass_GoesThroughTheInterface_AndAClassWithoutObjectsGivesNil() {
    var module = PrototypeFixture.Import("S.cs", $"{Types}public static class S {{ public static int G(I i) => i.M(); }}");
    var method = module.Types.OfType<IrInterfaceType>().First().Methods[0];
    IrFunction Calling(string name, string type) {
      var o = new IrLocal("o", IrType.Object(module.Types.OfType<IrClassType>().Single(declared => declared.Name == type)));
      return GoIr.Function(name, IrType.I32, [o], new IrReturn(new IrMethodCall(IrType.I32, method, GoIr.R(o), []) { Kind = IrMethodCallKind.Interface }));
    }

    var text = GoIr.Emit(module with { Functions = [.. module.Functions, Calling("first", "A"), Calling("second", "None")] });
    Assert.That(text, Does.Contain("return plyAAsI(o).M()\n").And.Contain("func plyNoneAsI(o *None) I {\n\tif o == nil {\n\t\treturn nil\n\t}\n\treturn nil\n}"));
  }

  /// <summary>Array elements, a choice and a cast as the IR has them, which the C# frontend writes otherwise.</summary>
  [Test]
  public void EveryOtherPlace_TakesTheObjectAsAnInterface() {
    var module = PrototypeFixture.Import("S.cs", $"{Types}public static class S {{ public static bool G(A a) => a == null; }}");
    var (contract, type) = (IrType.Object(module.Types.OfType<IrInterfaceType>().First()), IrType.Object(module.Types.OfType<IrClassType>().First()));
    var (a, q, all, at) = (new IrLocal("a", type), new IrLocal("q", IrType.Bool), new IrLocal("all", IrType.Array(contract)), new IrLocal("at", contract));
    var text = GoIr.Emit(module with { Functions = [.. module.Functions,
      GoIr.Function("store", IrType.Void, [all, a], new IrStore(GoIr.R(all), GoIr.I(0), GoIr.R(a))),
      GoIr.Function("choose", contract, [q, a], new IrReturn(new IrConditional(GoIr.R(q), new IrCast(contract, GoIr.R(a)), new IrNull(contract)))),
      GoIr.Function("cast", IrType.Bool, [a, q], new IrDeclare(at, new IrCast(contract, GoIr.R(a))), new IrReturn(new IrIsNull(GoIr.R(at))))
    ] });
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("all[0] = plyAAsI(a)\n"));
      Assert.That(text, Does.Contain("\tif q {\n\t\treturn plyAAsI(a)\n\t}\n\treturn nil\n"));
      Assert.That(text, Does.Contain("at := plyAAsI(a)\n"));
    });
  }

}
