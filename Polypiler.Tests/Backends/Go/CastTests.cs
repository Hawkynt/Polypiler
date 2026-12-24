using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Type tests and casts in Go (#2914): a generated function with a type switch on the object, one case per
/// class with objects that is the target or derives from it, and no switch where the static type already
/// answers. <c>be-go-casts.feature</c> compares what the package computes with .NET.
/// </summary>
[TestFixture]
public sealed class CastTests {

  private const string Classes = "public class A { public int X; } public class B : A { } public class C : B { } public class D : A { } public abstract class E : A { } public class F : E { } public abstract class None : A { } ";

  private static string Emit(string body) => GoIr.Emit(PrototypeFixture.Import("S.cs", $"{Classes}public static class S {{ static A Make() => new C(); static B MakeB() => new C(); {body} }}"));

  [Test]
  public void AnAsCast_IsATypeSwitchOnTheObject() {
    var text = Emit("public static B G() => Make() as B;");
    Assert.That(text, Does.Contain("return plyAAsB(make_())\n"));
    Assert.That(text, Does.Contain("func plyAAsB(o *A) *B {\n\tif o == nil {\n\t\treturn nil\n\t}\n\tswitch d := o.Object().(type) {\n\tcase *B:\n\t\treturn d\n\tcase *C:\n\t\treturn &d.B\n\t}\n\treturn nil\n}"));
  }

  [Test]
  public void ATest_AsksTheSameFunction() {
    var text = Emit("public static bool Is() => Make() is B; public static bool Not() => !(Make() is B);");
    Assert.That(text, Does.Contain("func Is() bool {\n\treturn plyAAsB(make_()) != nil\n}").And.Contain("func Not() bool {\n\treturn plyAAsB(make_()) == nil\n}"));
    Assert.That(text.Split("func plyAAsB(").Length, Is.EqualTo(2), "one function");
  }

  [Test]
  public void ACast_PanicsForAnObjectOfAnotherClass() {
    var text = Emit("public static B G() => (B)Make();");
    Assert.That(text, Does.Contain("return plyAToB(make_())\n"));
    Assert.That(text, Does.Contain("func plyAToB(o *A) *B {\n\td := plyAAsB(o)\n\tif d == nil && o != nil {\n\t\tpanic(\"invalid cast\")\n\t}\n\treturn d\n}"));
  }

  [Test]
  public void AnAbstractTarget_HasTheCasesOfTheClassesBelow_AndOneWithoutObjectsNone() {
    Assert.That(Emit("public static bool G() => Make() is E;"), Does.Contain("switch d := o.Object().(type) {\n\tcase *F:\n\t\treturn &d.E\n\t}"));
    Assert.That(Emit("public static bool G() => Make() is None;"), Does.Contain("func plyAAsNone(o *A) *None {\n\treturn nil\n}"));
  }

  [Test]
  public void ATestTheStaticTypeAnswers_NeedsNoSwitch() {
    var text = Emit("public static bool Own() => Make() is A; public static bool Base() => MakeB() is A; public static bool Known() { var b = new B(); return b is A; }");
    Assert.That(text, Does.Contain("func Own() bool {\n\treturn make_() != nil\n}").And.Contain("func Base() bool {\n\treturn makeB() != nil\n}").And.Contain("b := NewB()\n\treturn b != nil"));
    Assert.That(text, Does.Not.Contain(".(type)"));
  }

  /// <summary>Two classes neither of which derives from the other, which the C# compiler refuses and the IR allows: only <c>null</c> is cast.</summary>
  [Test]
  public void AnUnrelatedClass_IsNeverTheObjects() {
    var module = PrototypeFixture.Import("S.cs", $"{Classes}public static class S {{ public static bool G(B b) => b == null; }}");
    IrType Of(string name) => IrType.Object(module.Types.OfType<IrClassType>().Single(type => type.Name == name));
    var value = new IrLocal("b", Of("B"));
    var text = GoIr.Emit(module with { Functions = [.. module.Functions, new("Test", true, IrType.Bool, [value], [], new IrBlock([new IrReturn(new IrTypeTest(new IrLocalRef(value), Of("D")))]))] });
    Assert.That(text, Does.Contain("return plyBAsD(b) != nil").And.Contain("func plyBAsD(o *B) *D {\n\treturn nil\n}"));
  }

  [TestCase("public interface I { int M(); } public class A { public int X; } public class B : A, I { public int M() => 1; } public static class S { public static bool F(A a) => a is I; }")]
  [TestCase("public interface I { int M(); } public class A { public int X; } public class B : A { } public static class S { public static bool F(I i) => i is A; }")]
  public void AnInterface_IsRefused(string source) {
    var problems = GoIr.Problems(PrototypeFixture.Import("S.cs", source));
    Assert.That(problems, Has.Some.Contains(GoEmitter.TypeUnsupported).And.Some.Contains("'TypeTest'"));
  }

}
