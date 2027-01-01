using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;

namespace Polypiler.Tests.Acceptance.Kotlin;

/// <summary>
/// Inner classes of Kotlin as JavaScript, run by <c>node</c> (#4718): an inner class at any depth
/// reaches the private members of the classes around it. The expected values are those of
/// <c>kotlinc</c> 2.4.21 for <c>f(0)</c>, <c>f(1)</c> and <c>f(5)</c>.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd")]
[Layer("core")]
public sealed class KotlinInnerClassesJavaScriptTests {

  private static readonly ProfileCase[] _profiles = [new("es5", "cjs", false, null), ProfileCase.Default];

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() {
    this._directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this._directory);
  }

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private void Runs(string source, string[] expected, params ProfileCase[] profiles) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Module, Is.Not.Null, string.Join(Environment.NewLine, result.Diagnostics));
    PrototypeCall[] calls = [new("f", [0]), new("f", [1]), new("f", [5])];
    Assert.That(calls.Select(call => PrototypeFixture.InterpretedOutcome(result.Module!, call)), Is.EqualTo(expected), "interpreter");
    foreach (var profile in profiles) {
      var text = LegalizedJavaScript.Emit(result.Module!, profile.Parsed).Single().Content;
      var file = $"Snippet{Guid.NewGuid():N}{profile.Parsed.Extension}";
      File.WriteAllText(Path.Combine(this._directory, file), text);
      Assert.That(Toolchain.NodeOutcomes(this._directory, file, calls, false, profile.Mode, profile.Global), Is.EqualTo(expected), $"{profile}\n{text}");
    }
  }

  [Test]
  public void TheSecondLevel_ReadsThePropertiesAroundIt()
    => this.Runs("class A(val x: Int) { inner class B(val y: Int) { inner class D { fun s() = x * 100 + y } } }\nfun f(a: Int): Int = A(a + 4).B(3).D().s()", ["403", "503", "903"], _profiles);

  [Test]
  public void TheSecondLevel_WritesAPropertyOfTheFirstAndCallsItsPrivateMethod()
    => this.Runs("""
      class A(var x: Int) {
        private fun hid(k: Int): Int = k * 3 + x
        inner class B(val y: Int) {
          private var z: Int = 2
          inner class D { fun s(k: Int): Int { x = x + k; z += k; return hid(k) + this@A.x * 100 + y + z + this@B.y } }
        }
      }
      fun f(a: Int): Int { val o = A(a + 4); return o.B(3).D().s(5) * 1000 + o.x }
      """, ["937009", "1038010", "1442014"], _profiles);

  [Test]
  public void AnArgumentForABaseClass_ReadsTheInstancesAround()
    => this.Runs("""
      open class P(val n: Int)
      class A(val x: Int) {
        inner class C(val q: Int) { fun t(): Int = x + q
          inner class G(k: Int) : P(x * k + q) { fun w(): Int = x * 1000 + n + t() } }
      }
      fun f(a: Int): Int { val o = A(a + 4); val c = o.C(3); return c.t() + c.G(2).w() * 100 }
      """, ["401807", "502108", "903312"], _profiles);

  [Test]
  public void AnObjectExpressionInTheSecondLevel_WritesAPropertyOfTheFirst()
    => this.Runs("""
      interface S { fun s(): Int }
      class A(var x: Int) { inner class B(val y: Int) { inner class D(val k: Int) { fun m(): S = object : S { override fun s(): Int { x += 1; return x * 100 + y * 10 + k } } } } }
      fun f(a: Int): Int { val o = A(a); return o.B(3).D(7).m().s() + o.x }
      """, ["138", "239", "643"], _profiles);

  [Test]
  public void ABaseAndADerivedClassWithAPrivatePropertyOfOneName_KeepTwo()
    => this.Runs("""
      open class P(val n: Int) {
        private var z: Int = n * 2
        inner class I { fun r(): Int { z += 1; return z } }
        fun i(): Int = I().r()
        fun own(): Int = z
      }
      class Q(n: Int) : P(n) {
        private var z: Int = n * 5
        private fun hid(k: Int): Int = z + k
        private val twice: Int get() = z * 2
        inner class J { fun r(): Int { z += 2; return listOf(1, 2).sumOf { z += it; z } + hid(1) + twice } }
        fun j(): Int = J().r()
        fun mine(): Int = z
      }
      fun f(a: Int): Int { val q = Q(a + 1); return q.i() * 1000000 + q.j() * 10000 + q.own() * 100 + q.mine() }
      """, ["3490310", "5740515", "14741335"], _profiles);

  // Nothing but the two private members (#4741): below ECMAScript 2022 each is a property of its own.
  [Test]
  public void ABaseAndADerivedClassWithoutInnerClasses_KeepTwo()
    => this.Runs("""
      open class P(val n: Int) { private var z: Int = n * 2; fun own(): Int = z }
      class Q(n: Int) : P(n) { private var z: Int = n * 5; fun mine(): Int = z }
      fun f(a: Int): Int { val q = Q(a + 1); return q.own() * 100 + q.mine() }
      """, ["205", "410", "1230"], [.. _profiles, new("es2015", "esm", false, null), new("es2017", "esm", false, null), new("es2020", "esm", false, null)]);

}
