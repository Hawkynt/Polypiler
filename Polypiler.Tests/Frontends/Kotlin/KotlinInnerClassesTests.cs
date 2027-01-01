using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Inner classes (#2725): the instance of the class around them is a property their constructor takes
/// first, through which the members of that class and <c>this@Outer</c> are reached. The outcomes are
/// those of <c>kotlinc</c> 2.4.21; the fixture <c>InnerClasses.kt</c> holds the behavior against it
/// and the compiled C#.
/// </summary>
[TestFixture]
public sealed class KotlinInnerClassesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // The members of the outer class, its own of a name first, a lambda, two instances, two levels,
  // a property of the source named like the hidden one, defaults and named arguments, a superclass.
  // The arguments for a base class read the instance around before the inner one holds it: a class of the module, one of the library, two levels.
  [TestCase("open class Base(val k: Int) { open fun v() = \"$k\" }\nclass M(val b: Int) { inner class I : Base(b + 1) { override fun v() = super.v() + b }; fun go() = I().v() }\nfun f(a: Int): String = M(a).go()", 4, "54")]
  [TestCase("class M(val b: Int) { inner class E : IllegalStateException(\"no $b\"); fun go(): Int { throw E() } }\nfun f(a: Int): String = try { \"\" + M(a).go() } catch (e: IllegalStateException) { \"\" + e.message }", 4, "no 4")]
  [TestCase("open class Base(val k: Int)\nclass A(val x: Int) { inner class B(val y: Int) { inner class D : Base(this@A.x * 10 + y) }; fun go() = B(3).D().k }\nfun f(a: Int): Int = A(a).go()", 4, "43")]
  [TestCase("class C1(val k: Int) { inner class I { fun g() = k * 2 }; fun h() = I().g() }\nfun f(a: Int): Int = C1(a).h()", 0, "0")]
  [TestCase("class C1(val k: Int) { inner class I { fun g() = k * 2 }; fun h() = I().g() }\nfun f(a: Int): Int = C1(a).h()", 3, "6")]
  [TestCase("class C1(val k: Int) { inner class I { fun g() = k * 2 }; fun h() = I().g() }\nfun f(a: Int): Int = C1(a).h()", -2, "-4")]
  [TestCase("class C2 { val n = 1; inner class I { val n = 2; fun g() = n * 10 + this@C2.n } }\nfun f(a: Int): Int = C2().I().g() + a", 0, "21")]
  [TestCase("class C2 { val n = 1; inner class I { val n = 2; fun g() = n * 10 + this@C2.n } }\nfun f(a: Int): Int = C2().I().g() + a", 3, "24")]
  [TestCase("class C2 { val n = 1; inner class I { val n = 2; fun g() = n * 10 + this@C2.n } }\nfun f(a: Int): Int = C2().I().g() + a", -2, "19")]
  [TestCase("class C3 { fun v() = 1; inner class I { fun v() = 2; fun g() = v() * 10 + this@C3.v() } }\nfun f(a: Int): Int = C3().I().g() + a", 0, "21")]
  [TestCase("class C3 { fun v() = 1; inner class I { fun v() = 2; fun g() = v() * 10 + this@C3.v() } }\nfun f(a: Int): Int = C3().I().g() + a", 3, "24")]
  [TestCase("class C3 { fun v() = 1; inner class I { fun v() = 2; fun g() = v() * 10 + this@C3.v() } }\nfun f(a: Int): Int = C3().I().g() + a", -2, "19")]
  [TestCase("class C4 { var t = 0; inner class I { fun add(n: Int) { (1..n).forEach { t += it } } }; fun run(n: Int): Int { I().add(n); I().add(n); return t } }\nfun f(a: Int): Int = C4().run(a)", 0, "0")]
  [TestCase("class C4 { var t = 0; inner class I { fun add(n: Int) { (1..n).forEach { t += it } } }; fun run(n: Int): Int { I().add(n); I().add(n); return t } }\nfun f(a: Int): Int = C4().run(a)", 3, "12")]
  [TestCase("class C4 { var t = 0; inner class I { fun add(n: Int) { (1..n).forEach { t += it } } }; fun run(n: Int): Int { I().add(n); I().add(n); return t } }\nfun f(a: Int): Int = C4().run(a)", -2, "0")]
  [TestCase("class C5(val k: Int) { inner class I { fun g() = k } }\nfun f(a: Int): Int { val c1 = C5(a); val c2 = C5(2); val i = c1.I(); val j = c2.I(); return i.g() * 10 + j.g() }", 0, "2")]
  [TestCase("class C5(val k: Int) { inner class I { fun g() = k } }\nfun f(a: Int): Int { val c1 = C5(a); val c2 = C5(2); val i = c1.I(); val j = c2.I(); return i.g() * 10 + j.g() }", 3, "32")]
  [TestCase("class C5(val k: Int) { inner class I { fun g() = k } }\nfun f(a: Int): Int { val c1 = C5(a); val c2 = C5(2); val i = c1.I(); val j = c2.I(); return i.g() * 10 + j.g() }", -2, "-18")]
  [TestCase("class A6(val x: Int) { inner class B(val y: Int) { inner class D { fun s() = x * 100 + y } } }\nfun f(a: Int): Int = A6(a).B(3).D().s()", 0, "3")]
  [TestCase("class A6(val x: Int) { inner class B(val y: Int) { inner class D { fun s() = x * 100 + y } } }\nfun f(a: Int): Int = A6(a).B(3).D().s()", 3, "303")]
  [TestCase("class A6(val x: Int) { inner class B(val y: Int) { inner class D { fun s() = x * 100 + y } } }\nfun f(a: Int): Int = A6(a).B(3).D().s()", -2, "-197")]
  [TestCase("class C7(val outer: Int) { inner class I { fun g() = outer + 1 } }\nfun f(a: Int): Int = C7(a).I().g()", 0, "1")]
  [TestCase("class C7(val outer: Int) { inner class I { fun g() = outer + 1 } }\nfun f(a: Int): Int = C7(a).I().g()", 3, "4")]
  [TestCase("class C7(val outer: Int) { inner class I { fun g() = outer + 1 } }\nfun f(a: Int): Int = C7(a).I().g()", -2, "-1")]
  [TestCase("class C8(val k: Int) { inner class I(val p: Int = 4, val q: Int = 5) { fun g() = p * 100 + q * 10 + k } }\nfun f(a: Int): Int = C8(1).I(q = a).g()", 0, "401")]
  [TestCase("class C8(val k: Int) { inner class I(val p: Int = 4, val q: Int = 5) { fun g() = p * 100 + q * 10 + k } }\nfun f(a: Int): Int = C8(1).I(q = a).g()", 3, "431")]
  [TestCase("class C8(val k: Int) { inner class I(val p: Int = 4, val q: Int = 5) { fun g() = p * 100 + q * 10 + k } }\nfun f(a: Int): Int = C8(1).I(q = a).g()", -2, "381")]
  [TestCase("open class Base9(val b: Int)\nclass C9(val k: Int) { inner class I : Base9(7) { fun g() = b * 10 + k } }\nfun f(a: Int): Int = C9(a).I().g()", 0, "70")]
  [TestCase("open class Base9(val b: Int)\nclass C9(val k: Int) { inner class I : Base9(7) { fun g() = b * 10 + k } }\nfun f(a: Int): Int = C9(a).I().g()", 3, "73")]
  [TestCase("open class Base9(val b: Int)\nclass C9(val k: Int) { inner class I : Base9(7) { fun g() = b * 10 + k } }\nfun f(a: Int): Int = C9(a).I().g()", -2, "68")]
  public void AnInnerClass_ReachesTheInstanceAroundIt(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  /// <summary>The instance around an inner class is a private property of the class's own, the first parameter of its constructor.</summary>
  [Test]
  public void TheOuterInstance_IsThePrivateFirstParameter() {
    var module = Import("class C(val k: Int) {\n  inner class I(val n: Int)\n}\nfun f(a: Int): Int = C(a).I(2).n");
    var inner = module.Types.OfType<IrClassType>().Single(type => type.Name == "C_I");
    Assert.Multiple(() => {
      Assert.That(inner.Fields.Select(field => field.Name), Is.EqualTo(new[] { "outer", "n" }));
      Assert.That(inner.Fields[0].Type, Is.EqualTo(IrType.Object(module.Types.OfType<IrClassType>().Single(type => type.Name == "C"))));
    });
  }

  /// <summary>The name <c>outer</c> anywhere in the source, in each kind of place that declares or uses a name, moves the hidden property to <c>outer2</c>.</summary>
  [TestCase("object outer {\n  val x = 1\n}")]
  [TestCase("val outer = 1")]
  [TestCase("fun outer(): Int = 1")]
  [TestCase("fun g(outer: Int): Int = outer")]
  [TestCase("fun g(): Int {\n  val outer = 1\n  return outer\n}")]
  [TestCase("fun g(): Int = listOf(1).sumOf { outer -> 2 }")]
  [TestCase("fun g(): Int = listOf(1 to 2).sumOf { (outer, b) -> b }")]
  [TestCase("fun g(): Int {\n  fun outer() = 1\n  return 2\n}")]
  [TestCase("fun g(): Int {\n  class outer\n  return 2\n}")]
  [TestCase("interface J {\n  fun run()\n}\nfun g(): J = object : J {\n  override fun run() {\n    val outer = 1\n  }\n}")]
  [TestCase("class outer")]
  [TestCase("class D(val outer: Int)")]
  [TestCase("class D(val k: Int = \"outer\".length.let { outer -> 1 })")]
  [TestCase("open class B(val b: Int)\nval outer = 1\nclass D : B(outer)")]
  [TestCase("class D(val k: Int)\nfun g(d: D): Int = d.k.let { outer -> outer }")]
  [TestCase("class D(val outer: Int)\nfun g(d: D): Int = d.outer")]
  public void ANameTheSourceUses_IsNotTaken(string declaration) {
    var module = Import(declaration + "\nclass C {\n  inner class I\n}\nfun f(a: Int): Int = a");
    Assert.That(module.Types.OfType<IrClassType>().Single(type => type.Name == "C_I").Fields.Select(field => field.Name), Is.EqualTo(new[] { "outer2" }));
  }

  /// <summary>A nested class that is no inner class keeps a first parameter named <c>outer</c> as its own, with or without inner classes in the file.</summary>
  [TestCase("")]
  [TestCase("class D {\n  inner class I\n}\n")]
  public void ANestedClassWithAParameterNamedOuter_IsNoInnerClass(string other)
    => Assert.That(Run(other + "class C {\n  class N(val outer: Int)\n}\nfun f(a: Int): Int = C.N(a).outer", 5), Is.EqualTo("5"));

  /// <summary>The next free name after two the source uses.</summary>
  [Test]
  public void TwoNamesTheSourceUses_AreNotTaken()
    => Assert.That(Import("class C(val outer: Int, val outer2: Int) {\n  inner class I\n}\nfun f(a: Int): Int {\n  C(a, 1).I()\n  return a\n}").Types.OfType<IrClassType>().Single(type => type.Name == "C_I").Fields.Select(field => field.Name),
      Is.EqualTo(new[] { "outer3" }));

  // Inner classes outside the subset, this@ of no class around, and an inner class made through its class's name.
  [TestCase("class C<T>(val t: T) {\n  inner class I\n}\nfun f(a: Int): Int = a", "PLY1640")]
  [TestCase("class C {\n  inner data class D(val x: Int)\n}\nfun f(a: Int): Int = a", "PLY1640")]
  [TestCase("enum class E {\n  X;\n  inner class I\n}\nfun f(a: Int): Int = a", "PLY1640")]
  [TestCase("class C(val k: Int) {\n  fun g(): Int = this@D.k\n}\nfun f(a: Int): Int = a", "PLY1630")]
  [TestCase("fun Int.g(): Int = this@g + 1\nfun f(a: Int): Int = a.g()", "PLY1630")]
  [TestCase("class C {\n  inner class I\n}\nfun f(a: Int): Int {\n  C.I()\n  return a\n}", "PLY1640")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
