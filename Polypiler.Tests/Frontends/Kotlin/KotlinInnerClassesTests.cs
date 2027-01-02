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

  /// <summary>
  /// An inner class as the base class of another one (#4742): of the same class, in a chain, of a class further out, with the nearest
  /// instance around where that is of a derived class, of an object expression, and with the source using the names of the hidden property.
  /// </summary>
  [TestCase("class A(val x: Int) { open inner class B(val y: Int) { open fun t(): Int = x * 10 + y }; inner class C(val q: Int) : B(q + 1) { override fun t(): Int = x + q } }\nfun f(a: Int): Int { val o = A(a + 4); return o.C(3).t() + o.B(1).t() }", 0, "48")]
  [TestCase("class A(val x: Int) { open inner class B(val y: Int) { open fun t(): Int = x * 10 + y }; inner class D(val q: Int) : B(x + q) { fun u() = super.t() * 2 + y + x } }\nfun f(a: Int): Int = A(a).D(3).u()", 4, "105")]
  [TestCase("class A(val x: Int) { open inner class B(val y: Int) { open fun t(): Int = x * 10 + y }; open inner class E(val e: Int) : B(e * 2) { open fun w() = x + y + e }; inner class F : E(x + 1) { override fun w() = super.w() * 3 + this@A.x } }\nfun f(a: Int): Int { val i = A(a).F(); return i.w() * 100 + i.t() }", 4, "6150")]
  [TestCase("class O(val k: Int) { open inner class P(val p: Int = 7) { fun g() = k * 100 + p }; inner class M(val m: Int) { inner class N(val n: Int) : P(n + m) { fun h() = g() + m + n + k }; inner class Q : P() { fun h() = g() + m } } }\nfun f(a: Int): Int = O(a).M(4).N(5).h() * 1000 + O(a).M(4).Q().h()", 3, "321311")]
  [TestCase("open class T(val v: Int) { open inner class U { fun g() = v }; inner class V(w: Int) : T(w) { inner class W : U() { fun h() = g() * 10 + this@T.v }; fun q() = U().g() } }\nfun f(a: Int): Int = T(a).V(2).W().h() * 10 + T(a).V(2).q()", 1, "212")]
  [TestCase("class A(val x: Int) { open inner class B(val y: Int) { open fun t(): Int = x * 10 + y }; fun o(z: Int): Int { val b = object : B(z) { override fun t() = x + y + super.t() }; return b.t() } }\nfun f(a: Int): Int = A(a).o(5)", 4, "54")]
  [TestCase("class A(val outer: Int) { open inner class B(val outer2: Int) { fun t() = outer * 10 + outer2 }; inner class C : B(3) { fun u() = t() + outer } }\nfun f(a: Int): Int = A(a).C().u()", 4, "47")]
  public void AnInnerClass_DerivesFromAnInnerClass(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  /// <summary>The derived class holds the instance around it under a name of its own, as its base class holds one too.</summary>
  [Test]
  public void TheOuterInstanceOfADerivedInnerClass_HasItsOwnName() {
    var types = Import("class A {\n  open inner class B\n  open inner class C : B()\n  inner class D : C()\n}\nfun f(a: Int): Int = a").Types.OfType<IrClassType>().Where(type => type.Fields.Count > 0).ToDictionary(type => type.Name, type => type.Fields.Single().Name);
    Assert.That((types["A_B"], types["A_C"], types["A_D"]), Is.EqualTo(("outer", "outer2", "outer3")));
  }

  // No instance around: a nested class, which kotlinc refuses, a class in a function, an object of an extension; arguments that do not fit.
  [TestCase("class A {\n  open inner class B\n  class N : B()\n}\nfun f(a: Int): Int = a", "the inner class 'A.B' as the base class of one that no instance of 'A' is around")]
  [TestCase("class A {\n  open inner class B(val y: Int)\n  fun g(): Int {\n    class L : B(1)\n    return L().y\n  }\n}\nfun f(a: Int): Int = a", "the inner class 'A.B' as the base class of one that no instance of 'A' is around")]
  [TestCase("class A {\n  open inner class B\n}\nfun A.g(): A.B = object : A.B() {}\nfun f(a: Int): Int = a", "an object expression that derives from the inner class 'A.B' where no instance around it is the class's own")]
  [TestCase("class A {\n  open inner class B(val y: Int)\n  inner class C : B()\n}\nfun f(a: Int): Int = a", "the arguments for the constructor of 'A.B' do not fit it")]
  public void AnInnerBaseClassOutsideTheSubset_IsRefusedByName(string source, string message)
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics), Does.Contain("PLY1640").And.Contain(message));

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
