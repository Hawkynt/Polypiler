using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// Private members of one name in a base class and a derived class (#4741): written as properties they
/// are properties of one object, so each is <c>_name$Class</c>, and a member without a namesake stays
/// <c>_name</c>. What the code computes is decided by node in the acceptance tests.
/// </summary>
[TestFixture]
public sealed class JavaScriptPrivateNamesakeTests {

  private static IrModule Module(IrModule? module, System.Collections.IEnumerable diagnostics)
    => module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, diagnostics.Cast<object>()));

  private static IrModule Kotlin(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return Module(result.Module, result.Diagnostics);
  }

  private static string Emit(IrModule module, string level) {
    var profile = JavaScriptProfile.Parse(level);
    var text = LegalizedJavaScript.Emit(module, profile).Single().Content;
    Assert.That(GeneratedJavaScript.Problems(text, profile), Is.Empty, text);
    return text;
  }

  private static string Derived(string member, string level = "es2020", string basis = "private var z: Int = n * 2; fun own(): Int = z")
    => Emit(Kotlin("open class P(val n: Int) { " + basis + " }\nclass Q(n: Int) : P(n) { " + member + " }\nfun f(a: Int): Int { val q = Q(a); return q.own() + q.n }"), level);

  [TestCase("es5")]
  [TestCase("es2015")]
  [TestCase("es2017")]
  [TestCase("es2020")]
  public void TwoPrivateFieldsOfOneName_AreTwoProperties(string level)
    => Assert.That(Derived("private var z: Int = n * 5; fun mine(): Int = z", level),
      Does.Contain("return this._z$P;").And.Contain("return this._z$Q;").And.Not.Match(@"_z\b(?!\$)"));

  [Test]
  public void AtEcmaScript2022_EachKeepsItsPrivateName()
    => Assert.That(Derived("private var z: Int = n * 5; fun mine(): Int = z", "es2022"), Does.Contain("this.#z").And.Not.Contain("_z"));

  // What the derived class has: a method, a property with accessors, and members that are not private but are written with the name.
  [TestCase("private fun z(k: Int): Int = k + n; fun w(): Int = z(1)", "this._z$Q(")]
  [TestCase("private val z: Int get() = n + 7; fun w(): Int = z", "_z$Q")]
  [TestCase("val _z: Int = 3", "this._z = ")]
  [TestCase("fun _z(): Int = 3", "  _z() {")]
  public void EveryKindOfNamesake_MovesThePrivateMember(string member, string expected)
    => Assert.That(Derived(member), Does.Contain("return this._z$P;").And.Contain(expected));

  [TestCase("val z: Int = 3")]
  [TestCase("private var other: Int = 3; fun w(): Int { other += 1; return other }")]
  public void AMemberWithoutANamesake_KeepsItsName(string member)
    => Assert.That(Derived(member), Does.Contain("return this._z;").And.Not.Contain("$P").And.Not.Contain("$Q"));

  [Test]
  public void ThreeLevels_TheFirstAndTheLastAreToldApart() {
    var text = Emit(Kotlin("""
      open class P(val n: Int) { private var z: Int = n * 2; fun own(): Int = z }
      open class M(n: Int) : P(n)
      class Q(n: Int) : M(n) { private var z: Int = n * 5; fun mine(): Int = z }
      fun f(a: Int): Int { val q = Q(a); return q.own() * 100 + q.mine() }
      """), "es2020");
    Assert.That(text, Does.Contain("this._z$P").And.Contain("this._z$Q").And.Not.Contain("$M"));
  }

  [Test]
  public void TwoClassesDerivedFromOne_KeepTheirNames() {
    var text = Emit(Kotlin("""
      open class P(val n: Int)
      class Q(n: Int) : P(n) { private var z: Int = n * 5; fun q(): Int = z }
      class R(n: Int) : P(n) { private var z: Int = n * 3; fun r(): Int = z }
      fun f(a: Int): Int = Q(a).q() + R(a).r()
      """), "es2020");
    Assert.That(text, Does.Contain("this._z").And.Not.Contain("_z$"));
  }

  [Test]
  public void OverloadsOfABaseAndADerivedClass_AreFourMethods() {
    var text = Emit(Kotlin("""
      open class P(val n: Int) {
        private fun hid(k: Int): Int = if (k < 1) n else hid(k - 1) + 1
        private fun hid(s: String): Int = if (s.length < 1) n else hid("") + 2
        fun own(): Int = hid(3) + hid("ab")
      }
      class Q(n: Int) : P(n) {
        private fun hid(k: Int): Int = if (k < 1) n else hid(k - 1) + 3
        private fun hid(s: String): Int = if (s.length < 1) n else hid("") + 4
        fun mine(): Int = hid(3) + hid("ab")
      }
      fun f(a: Int): Int { val q = Q(a); return q.own() * 100 + q.mine() }
      """), "es2020");
    foreach (var name in new[] { "  _hid$P(", "  _hid$P$(", "  _hid$Q(", "  _hid$Q$(" })
      Assert.That(text, Does.Contain(name));
  }

  // A protected member is a property with an underscore at every level; a private name of the base class is no property.
  [TestCase("es2020", "return this._z$P;")]
  [TestCase("es2022", "return this.#z;")]
  public void AProtectedMemberBelow_KeepsItsName(string level, string expected) {
    var result = CSharpFrontend.Import("Snippet.cs", """
      public class P { private int z; public P(int n) { this.z = n * 2; } public int Own() => this.z; }
      public class Q : P { public Q(int n) : base(n) { } protected int _z(int k) => k < 1 ? 5 : this._z(k - 1) + 1; public int Mine() => this._z(3); }
      public static class S { public static int F(int a) { var q = new Q(a); return q.Own() * 100 + q.Mine(); } }
      """);
    Assert.That(Emit(Module(result.Module, result.Diagnostics), level), Does.Contain(expected).And.Contain("return this._z(3);").And.Not.Contain("$Q"));
  }

  [Test]
  public void SpecialisationsOfAPrivateMethod_AreMovedWithIt() {
    var result = JavaScriptFrontend.Import("snippet.js", """
      class P {
        /** @param {string|uint8[]} v @returns {int32} */
        #hid(v) { return typeof v === 'string' ? v.length : v.length * 3; }
        /** @returns {int32} */
        own() { return this.#hid([1]) + this.#hid("abc"); }
      }
      class Q extends P {
        /** @param {string|uint8[]} v @returns {int32} */
        _hid(v) { return typeof v === 'string' ? v.length * 10 : v.length * 5; }
        /** @returns {int32} */
        mine() { return this._hid([1]) + this._hid("abc"); }
      }
      export function f() { const q = new Q(); return q.own() * 100 + q.mine(); }
      """);
    var module = Module(result.Module, result.Diagnostics);
    Assert.That(module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).Count(method => method.IsSpecialisation), Is.EqualTo(4));
    var text = Emit(module, "es2020");
    foreach (var name in new[] { "_hid$1$P", "_hid$2$P", "_hid$1", "_hid$2" })
      Assert.That(text, Does.Contain($"  {name}("));
  }

}
