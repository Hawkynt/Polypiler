using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// A private member that code outside its class uses (#4718): JavaScript lets only the class that
/// declares <c>#name</c> read it, so the member is a property <c>_name</c>, and every other private
/// member stays <c>#name</c>. What the code computes is decided by node in the acceptance tests.
/// </summary>
[TestFixture]
public sealed class JavaScriptOpenedMemberTests {

  private const string Header = "// A private member that code outside its class uses is a '_'-prefixed property.";

  private static readonly JavaScriptProfile _es2020 = JavaScriptProfile.Parse("es2020");

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Emit(IrModule module, JavaScriptProfile? profile = null) {
    var chosen = profile ?? JavaScriptProfile.Default;
    var text = LegalizedJavaScript.Emit(module, chosen).Single().Content;
    // A private name outside its class is a syntax error where no class around declares one of that name.
    Assert.That(GeneratedJavaScript.Problems(text, chosen), Is.Empty, text);
    return text;
  }

  private static string Emit(string source) => Emit(Import(source));

  [Test]
  public void AnInnerClassAtTheSecondLevel_ReadsAPropertyOfTheFirst() {
    var text = Emit("class A(val x: Int) { inner class B(val y: Int) { inner class D { fun s() = x * 100 + y } } }\nfun f(a: Int): Int = A(a + 4).B(3).D().s()");
    Assert.That(text, Does.Contain("this.#outer._outer.x").And.Contain("  _outer = null;").And.Contain("  #outer = null;").And.Contain(Header));
  }

  [Test]
  public void AnInnerClassAtTheFirstLevel_KeepsThePrivateName() {
    var text = Emit("class A(val x: Int) { private val own = x + 1; fun o() = own; inner class B { fun s() = x } }\nfun f(a: Int): Int = A(a).B().s() + A(a).o()");
    Assert.That(text, Does.Contain("this.#outer.x").And.Contain("this.#own").And.Not.Contain("_outer").And.Not.Contain("_own").And.Not.Contain(Header));
  }

  // A store, also one in a lambda; a method; a property with accessors, read and written; a bound method.
  [TestCase("private var z = 1; inner class I { fun g(): Int { z = 5; return 1 } }", "this.#outer._z = 5;")]
  [TestCase("private var z = 1; inner class I { fun g(): (Int) -> Unit = { z = it } }", "._z = ")]
  [TestCase("private fun hid(k: Int): Int = if (k < 1) x else hid(k - 1) + 1; inner class I { fun g(): Int = hid(3) }", "this.#outer._hid(3)")]
  [TestCase("private var t: Int\n get() = x * 2\n set(v) { x = v }\n inner class I { fun g(): Int { t = 4; return t } }", "this.#outer._t = 4;")]
  [TestCase("private fun hid(k: Int): Int = if (k < 1) x else hid(k - 1) + 1; inner class I { fun g(): (Int) -> Int = this@C::hid }", "._hid(")]
  public void EachUseFromAnotherClass_OpensTheMember(string members, string expected)
    => Assert.That(Emit("class C(var x: Int) { " + members + " }\nfun f(a: Int): Int { C(a).I().g(); return a }"), Does.Contain(expected).And.Contain(Header));

  private const string Twice = "open class P(val n: Int) { private var z: Int = n * 2; inner class I { fun r(): Int { z += 1; return z } }; fun i(): Int = I().r() }\n";

  [Test]
  public void ABaseClassWithAMemberOfTheName_KeepsItsOwnProperty() {
    var text = Emit(Twice + "class Q(n: Int) : P(n) { private var z: Int = n * 5; inner class J { fun r(): Int { z += 2; return z } }; fun j(): Int = J().r() }\nfun f(a: Int): Int { val q = Q(a); return q.i() * 100 + q.j() }");
    Assert.That(text, Does.Contain("this.#outer._z$P").And.Contain("this.#outer._z$Q"));
  }

  // What a derived class calls its member: a public property, a public method and a private accessor each are the same property of the object.
  [TestCase("val _z: Int = 3", "this.#outer._z$P")]
  [TestCase("fun _z(): Int = 3", "this.#outer._z$P")]
  [TestCase("private val z: Int get() = n; fun w(): Int = z", "this.#outer._z$P")]
  [TestCase("val z: Int = 3", "this.#outer._z ")]
  [TestCase("fun z(): Int = 3", "this.#outer._z ")]
  public void ADerivedClassWithAMember_MovesTheOpenedOneOnlyWhereTheNamesAreEqual(string member, string expected)
    => Assert.That(Emit(Twice + "class Q(n: Int) : P(n) { " + member + " }\nfun f(a: Int): Int = Q(a).i()"), Does.Contain(expected));

  [Test]
  public void AClassThatIsNoRelative_MovesNothing()
    => Assert.That(Emit(Twice + "class Q(val _z: Int)\nfun f(a: Int): Int = P(a).i() + Q(a)._z"), Does.Contain("this.#outer._z ").And.Not.Contain("_z$"));

  // Declared before the private member and after it.
  [TestCase("class C(val _z: Int) { private var z = 1; ")]
  [TestCase("class C(a: Int) { private var z = 1; val _z: Int = a; ")]
  public void AMemberOfTheClassItself_KeepsItsName(string start)
    => Assert.That(Emit(start + "inner class I { fun g(): Int { z += 1; return z + _z } } }\nfun f(a: Int): Int = C(a).I().g()"),
      Does.Contain("this.#outer._z$C").And.Contain("this.#outer._z)"));

  [Test]
  public void BelowEcmaScript2022_NothingChanges() {
    var text = Emit(Import("class A(val x: Int) { inner class B(val y: Int) { inner class D { fun s() = x * 100 + y } } }\nfun f(a: Int): Int = A(a + 4).B(3).D().s()"), _es2020);
    Assert.That(text, Does.Contain("this._outer._outer.x").And.Contain("// Private members are '_'-prefixed properties at this level.").And.Not.Contain(Header));
  }

}
