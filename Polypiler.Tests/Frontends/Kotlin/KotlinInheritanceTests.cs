using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Interfaces and inheritance in the Kotlin frontend (#2367): what a snippet computes in the
/// interpreter, and the uses outside the subset refused with the code of their family. The fixture
/// <c>Inheritance.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinInheritanceTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Shapes = "interface S {\n  val n: Int\n  fun a(): Int\n  fun d(): Int = a() + n\n}\n"
    + "class Q(val s: Int) : S {\n  override val n: Int get() = 1\n  override fun a(): Int = s * s\n}\n"
    + "class R(override val n: Int, val w: Int) : S {\n  override fun a(): Int = w\n  override fun d(): Int = 100 + super.d()\n}\n";

  private const string Animals = "abstract class A(val legs: Int) {\n  abstract fun s(): Int\n  open fun w(): Int = legs\n  fun all(): Int = s() * 10 + w()\n}\n"
    + "open class D(legs: Int) : A(legs) {\n  override fun s(): Int = 1\n}\n"
    + "class P : D(4) {\n  override fun s(): Int = 2\n  override fun w(): Int = 50 + super.w()\n}\n";

  // Interfaces: abstract and default members, a property by getter and by constructor parameter, super of a default.
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S = Q(a); return s.d() }", 3, "10")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S = R(a, 2); return s.d() + s.n }", 3, "108")]
  [TestCase(Shapes + "fun f(a: Int): Int = listOf(Q(a), R(1, a)).sumOf { it.a() }", 3, "12")]
  [TestCase("interface I {\n  fun g(): Int = 5\n}\ninterface J : I {\n  fun h(): Int = g() * 2\n}\nclass C : J\nfun f(a: Int): Int = C().h() + a", 1, "11")]
  [TestCase("interface I {\n  val k: Int get() = 7\n}\nclass C : I\nfun f(a: Int): Int { val i: I = C(); return i.k + a }", 1, "8")]
  [TestCase("interface I {\n  fun g(): Int = 5\n}\nclass C : I {\n  override fun g(): Int = super<I>.g() + 1\n}\nfun f(a: Int): Int = C().g()", 0, "6")]
  // Classes: abstract, open, override, super, the base constructor's arguments.
  [TestCase(Animals + "fun f(a: Int): Int { val x: A = if (a > 0) P() else D(a); return x.all() }", 1, "74")]
  [TestCase(Animals + "fun f(a: Int): Int { val x: A = if (a > 0) P() else D(a); return x.all() }", -3, "7")]
  [TestCase("open class B(val x: Int) {\n  val y = x * 2\n}\nclass C(z: Int) : B(z + 1) {\n  val t = y + z\n}\nfun f(a: Int): Int = C(a).t", 2, "8")]
  [TestCase("open class B {\n  open fun g(): Int = 1\n}\nopen class C : B() {\n  final override fun g(): Int = 2\n}\nclass D : C()\nfun f(a: Int): Int { val b: B = D(); return b.g() }", 0, "2")]
  // Sealed hierarchies, type tests, casts and smart casts.
  [TestCase("sealed interface T\nclass X(val v: Int) : T\nclass Y(val w: Int) : T\nfun g(t: T): Int = when (t) {\n  is X -> t.v\n  is Y -> t.w * 10\n}\nfun f(a: Int): Int = g(X(a)) + g(Y(a))", 2, "22")]
  [TestCase("sealed class T\nclass X(val v: Int) : T()\nclass Y : T()\nfun f(a: Int): Int { val t: T = if (a > 0) X(a) else Y(); return when (t) {\n  is X -> t.v\n  else -> -1\n} }", 0, "-1")]
  [TestCase(Shapes + "fun f(a: Int): String { val s: S = if (a > 0) Q(a) else R(a, 1); return \"${s is Q} ${s !is Q} ${(s as? Q)?.s} ${(s as? R)?.w}\" }", 2, "true false 2 null")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S = R(a, 1); return (s as R).w }", 2, "1")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S = R(a, 1); return (s as Q).s }", 2, "trap: invalid cast")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S? = if (a > 0) R(a, 1) else null; return if (s is R) s.w else -1 }", 0, "-1")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S? = if (a > 0) R(a, 1) else null; val r = s as R?; return r?.w ?: -1 }", 0, "-1")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S? = if (a > 0) R(a, 4) else null; val r = s as R?; return r?.w ?: -1 }", 1, "4")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S? = if (a > 0) Q(a) else null; val r = s as? R; return r?.w ?: -1 }", 1, "-1")]
  [TestCase(Shapes + "fun f(a: Int): Boolean { val s: S? = null; return s is Q? }", 0, "true")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S = Q(a); return if (s is Q && s.s > 1) s.s else 0 }", 3, "3")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S = Q(a); return if (s !is Q || s.s > 1) 1 else 0 }", 1, "0")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S = Q(a); if (s !is Q) return -1; return s.s }", 4, "4")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S = Q(a); if (s is Q) { return s.s } else { return -s.a() } }", 4, "4")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S = R(1, a); return when {\n  s is Q -> s.s\n  else -> 0\n} }", 4, "0")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S = R(1, a); var n = 0; when (s) {\n  is Q -> n = s.s\n  !is Q -> n = 9\n}; return n }", 4, "9")]
  [TestCase(Shapes + "fun g(q: Q): Int = q.s\nfun f(a: Int): Int { val s: S = Q(a); if (s is Q) return g(s); return 0 }", 5, "5")]
  public void Hierarchies_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("interface I\nclass C(d: I) : I by d", "PLY1640")]
  [TestCase("class B\nclass C : B()", "PLY1640")]
  [TestCase("open class B\nopen class E\nclass C : B(), E()", "PLY1640")]
  [TestCase("open class B\ninterface I : B", "PLY1640")]
  [TestCase("interface I\nclass C : I()", "PLY1640")]
  [TestCase("open class B\nclass C : B", "PLY1640")]
  [TestCase("class C : Any()", "PLY1640")]
  [TestCase("open class A : B()\nopen class B : A()", "PLY1640")]
  [TestCase("interface I {\n  fun g(): Int\n}\nclass C : I", "PLY1640")]
  [TestCase("abstract class B {\n  abstract fun g(): Int\n}\nclass C : B()", "PLY1640")]
  [TestCase("class C {\n  abstract fun g(): Int\n}", "PLY1640")]
  [TestCase("abstract class C {\n  abstract fun g(): Int = 1\n}", "PLY1640")]
  [TestCase("class C {\n  override fun g(): Int = 1\n}", "PLY1640")]
  [TestCase("open class C {\n  open val g: Int = 1\n}", "PLY1640")]
  [TestCase("interface I {\n  var g: Int\n}\nclass C(override val g: Int) : I", "PLY1640")]
  [TestCase("class C(override val g: Int)", "PLY1640")]
  [TestCase("interface I {\n  var g: Int\n    get() = 1\n}", "PLY1640")]
  [TestCase("interface I {\n  val g: Int = 1\n}", "PLY1640")]
  [TestCase("object O {\n  override fun g(): Int = 1\n}", "PLY1640")]
  [TestCase("fun g(): Int\nfun f(): Int = 1", "PLY1630")]
  [TestCase("abstract class B\nfun f(): Int { val b = B(); return 1 }", "PLY1640")]
  [TestCase("fun f(): Int = super.hashCode()", "PLY1630")]
  [TestCase("interface I\ninterface J\nclass C : I, J {\n  fun g(): Int = super.hashCode()\n}", "PLY1630")]
  [TestCase("interface I {\n  fun g(): Int\n}\nclass C : I {\n  override fun g(): Int = super<I>.g()\n}", "PLY1630")]
  [TestCase("interface I\nclass C : I {\n  fun g(): Int = super<String>.length\n}", "PLY1630")]
  [TestCase("open class B\nclass C : B() {\n  fun g(): Int = super.nothing()\n}", "PLY1630")]
  [TestCase("open class B\nclass C : B() {\n  fun g(): Int = super.nothing\n}", "PLY1630")]
  [TestCase("open class B\nclass C : B() {\n  fun g(): Int { val s = super; return 1 }\n}", "PLY1630")]
  [TestCase("fun f(a: Int): Boolean = a is Int", "PLY1640")]
  [TestCase("open class B\nfun f(a: Int): Boolean = a is B", "PLY1640")]
  [TestCase("open class B\nfun f(a: Int): Int { val b = a as B; return 1 }", "PLY1640")]
  [TestCase("enum class E : Runnable { A }", "PLY1640")]
  public void UseOutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }

}
