using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Python.PythonIr;

namespace Polypiler.Tests.Backends.Python;

/// <summary>
/// The text of what <c>PythonContractsAndErrorsTests</c> runs: the names of the overloads of an interface, the
/// classes of the exceptions that were <c>Exception</c>, and the calls of the accessors of a base class.
/// </summary>
[TestFixture]
public sealed class ContractsAndErrorsTests {

  private static PythonTranslation Translated(string members) => PythonFixtures.Translate("using System;\n" + members, "Contracts.cs");

  private static string Python(string members) {
    var translated = Translated(members);
    Assert.That(translated.Source, Is.Not.Null, string.Join("; ", translated.Problems));
    return translated.Source!;
  }

  private static int Count(string text, string part) => text.Split(part).Length - 1;

  [Test]
  public void TheOverloadsOfAnInterface_HaveOneNameEachInItAndItsClasses() {
    var text = Python("""
      public interface I { int Get(); int Get(int x); }
      public sealed class A : I { public int Get() => 1; public int Get(int x) => x; }
      public static class S { public static int F() { I a = new A(); return a.Get() + a.Get(2); } }
      """);
    Assert.That((Count(text, "def get(self)"), Count(text, "def get_2(self, x: int)")), Is.EqualTo((2, 2)), text);
    Assert.That(text, Does.Contain("a.get()").And.Contain("a.get_2(2)"));
  }

  [Test]
  public void AnOverloadOfTheClassAlone_LeavesTheNameToTheInterface() {
    var text = Python("""
      public interface I { int Get(int x); }
      public sealed class A : I { public int Get() => 1; public int Get(int x) => x; }
      public static class S { public static int F() { I a = new A(); return a.Get(2) + new A().Get(); } }
      """);
    Assert.That(Count(text, "def get(self, x: int)"), Is.EqualTo(2), text);
    Assert.That(text, Does.Contain("def get_2(self)"));
  }

  [Test]
  public void InterfacesNoObjectHasBoth_KeepTheNameOfTheSource() {
    var text = Python("""
      public interface I { int Get(); }
      public interface J { int Get(int x); }
      public sealed class A : I { public int Get() => 1; }
      public sealed class B : J { public int Get(int x) => x; }
      public static class S { public static int F() { I a = new A(); J b = new B(); return a.Get() + b.Get(2); } }
      """);
    Assert.That(text, Does.Not.Contain("get_2"));
  }

  [Test]
  public void AMethodAnInterfaceDeclaresAgain_IsTheOneItExtends() {
    var module = KotlinFrontend.Import("again.kt", """
      interface Root { fun f(x: Int): Int }
      interface Sub : Root { fun f(): Int
        override fun f(x: Int): Int }
      class C : Sub { override fun f() = 7
        override fun f(x: Int) = x * 2 }
      fun g(a: Int): Int { val x: Sub = C()
        val y: Root = x
        return x.f() * 100 + x.f(a) * 10 + y.f(a) }
      """).Module!;
    var text = PythonFixtures.Translate(module).Source!;
    Assert.That((Count(text, "def f(self, x: int)"), Count(text, "def f_2(self)")), Is.EqualTo((3, 2)), text);
  }

  [Test]
  public void TwoBodiesForOneMethodOfTwoInterfaces_AreRefused() {
    var (i, j) = (new IrInterfaceType("I"), new IrInterfaceType("J"));
    var (getI, getJ) = (new IrMethod("Get", "I.Get", false) { Dispatch = IrDispatch.Abstract }, new IrMethod("Get", "J.Get", false) { Dispatch = IrDispatch.Abstract });
    i.DefineMembers([getI], [], []);
    j.DefineMembers([getJ], [], []);
    var (a, b) = (new IrClassType("A"), new IrClassType("B"));
    Implement(a, new IrMethod("Get", "A.Get", false) { Implements = [getI, getJ] });
    Implement(b, new IrMethod("Get", "B.Get", false) { Implements = [getI] }, new IrMethod("Get", "B.Get.2", false) { Implements = [getJ] });
    IrFunction Body(string name, IrType type, params IrStmt[] body) => Function(name, name.EndsWith("ctor", System.StringComparison.Ordinal) ? IrType.Void : IrType.I32, [L("this", type)], body);
    IrModule Module(params IrClassType[] classes) => new("M", [
      Body("I.Get", IrType.Object(i)), Body("J.Get", IrType.Object(j)),
      .. classes.SelectMany(type => new[] { Body(type.Name + "..ctor", IrType.Object(type)) }.Concat(type.Methods.Select(method => Body(method.Function, IrType.Object(type), new IrReturn(I(1))))))
    ]) { Types = [i, j, .. classes] };

    Assert.That(Problems(Module(a, b)), Has.Count.EqualTo(1).And.One.Contains("the class 'B', which another class implements with one method"));

    // Without the class that joins them the two are methods of their own.
    Assert.That(Emit(Module(b)), Does.Contain("def get(self)").And.Contain("def get_2(self)"));

    void Implement(IrClassType type, params IrMethod[] methods) {
      type.Define([]);
      type.Inherit(null, [i, j]);
      type.DefineMembers([new IrConstructor(type.Name + "..ctor")], methods, [], []);
    }
  }

  [Test]
  public void EveryExceptionClass_HasAPythonClassOfItsOwn() {
    var classes = IrExceptionClass.All.Select(PythonEmitter.ExceptionClass).ToList();
    Assert.That(classes, Is.Unique);
    Assert.That(classes, Is.SubsetOf(PythonNaming.Reserved));
  }

  [TestCase("NotSupportedException", "raise NotSupportedError(\"m\")", "class NotSupportedError(Exception):")]
  [TestCase("InvalidOperationException", "raise RuntimeError(\"m\")", "")]
  public void AThrow_DeclaresItsClassWherePythonHasNone(string thrown, string expected, string declared) {
    var text = Python("public static class S { public static int F() => throw new " + thrown + "(\"m\"); }");
    Assert.That(text, Does.Contain(expected).Or.Contain(expected["raise ".Length..]));
    Assert.That(text, declared.Length > 0 ? Does.Contain(declared) : Does.Not.Contain("NotSupportedError"));
  }

  [Test]
  public void AnIoError_IsPythonsOsError() {
    var caught = L("e", IrType.Object(IrExceptionClass.IoError));
    var function = Function("f", IrType.I32, [], new IrTry(
      Block(new IrThrow(new IrNew(IrType.Object(IrExceptionClass.IoError), IrExceptionClass.Constructor(IrExceptionClass.IoError, 1), [new IrStrConst("io")]))),
      [new IrCatch(IrExceptionClass.IoError, caught, null, Block(new IrReturn(I(1))))], null));
    var text = Emit(new IrModule("M", [function with { Locals = [caught] }]));
    Assert.That(text, Does.Contain("raise OSError(\"io\")").And.Contain("except OSError"));
  }

  [Test]
  public void AClassOfTheModuleWithTheNameOfAnError_StepsAside()
    => Assert.That(Python("public class NotSupportedError { public int N = 3; } public static class S { public static int F() { if (new NotSupportedError().N > 4) throw new NotSupportedException(); return 1; } }"),
      Does.Contain("class NotSupportedError(Exception):").And.Contain("class NotSupportedError_:"));

  [Test]
  public void TheAccessorsOfABaseClass_AreCalledThroughSuper() {
    var field = new IrField("held", IrType.I32, false);
    var (a, b) = (new IrClassType("A"), new IrClassType("B"));
    var (getA, setA) = (Accessor("A.get_P", IrMethodKind.Getter, null), Accessor("A.set_P", IrMethodKind.Setter, null));
    var (getB, setB) = (Accessor("B.get_P", IrMethodKind.Getter, getA), Accessor("B.set_P", IrMethodKind.Setter, setA));
    a.Define([field]);
    a.DefineMembers([new IrConstructor("A..ctor")], [getA, setA], [new IrProperty("P", IrType.I32) { Getter = getA, Setter = setA }], []);
    b.Define([]);
    b.Inherit(a, []);
    b.DefineMembers([new IrConstructor("B..ctor")], [getB, setB], [new IrProperty("P", IrType.I32) { Getter = getB, Setter = setB }], []);
    var (selfA, selfB) = (L("this", IrType.Object(a)), L("this", IrType.Object(b)));
    var (v, w) = (L("v", IrType.I32), L("v", IrType.I32));
    var text = Emit(new IrModule("M", [
      Function("A..ctor", IrType.Void, [selfA]),
      Function("A.get_P", IrType.I32, [selfA], new IrReturn(new IrFieldLoad(R(selfA), field))),
      Function("A.set_P", IrType.Void, [selfA, v], new IrFieldStore(R(selfA), field, R(v))),
      Function("B..ctor", IrType.Void, [selfB], new IrExprStmt(new IrCall("A..ctor", IrType.Void, [R(selfB)]))),
      Function("B.get_P", IrType.I32, [selfB], new IrReturn(new IrMethodCall(IrType.I32, getA, R(selfB), []) { Kind = IrMethodCallKind.Base })),
      Function("B.set_P", IrType.Void, [selfB, w], new IrExprStmt(new IrMethodCall(IrType.Void, setA, R(selfB), [R(w)]) { Kind = IrMethodCallKind.Base }))
    ]) { Types = [a, b] });
    Assert.That(text, Does.Contain("return super().p").And.Contain("super(B, type(self)).p.fset(self, v)"));

    static IrMethod Accessor(string function, IrMethodKind kind, IrMethod? overrides)
      => new("P", function, false) { Kind = kind, Dispatch = overrides is null ? IrDispatch.Virtual : IrDispatch.Override, Overrides = overrides };
  }

}
