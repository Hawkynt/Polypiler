using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Callable references and class literals in the Kotlin frontend (#2366): what a snippet computes in
/// the interpreter, and the uses outside the subset refused with the code of their family. The
/// fixture <c>References.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinReferencesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Gauge = "class Gauge(var level: Int) {\n  fun read(): Int = level\n  fun scaled(factor: Int): Int = level * factor\n}\n";

  // A function of the file, as a value, passed, and inlined.
  [TestCase("fun sq(x: Int): Int = x * x\nfun f(a: Int): Int { val g = ::sq; return g(a) }", 3, "9")]
  [TestCase("fun sq(x: Int): Int = x * x\nfun twice(x: Int, g: (Int) -> Int): Int = g(g(x))\nfun f(a: Int): Int = twice(a, ::sq)", 2, "16")]
  [TestCase("fun sq(x: Int): Int = x * x\nfun f(a: Int): String = listOf(1, a).map(::sq).toString()", 3, "[1, 9]")]
  [TestCase("fun odd(x: Int): Boolean = x % 2 != 0\nfun f(a: Int): Int = listOf(1, 2, a).count(::odd)", 3, "2")]
  [TestCase("fun j(l: Int, r: Int): Int = l * 10 + r\nfun f(a: Int): Int = listOf(1, 2, a).fold(0, ::j)", 3, "123")]
  [TestCase("fun sq(x: Int): Int = x * x\nfun f(a: Int): Int = a.let(::sq)", 5, "25")]
  [TestCase("fun sq(x: Int): Int = x * x\nfun f(a: Int): Int = (::sq)(a)", 4, "16")]
  [TestCase("class B(var n: Int) {\n  fun add(x: Int) { n += x }\n}\nfun f(a: Int): Int { val b = B(1); listOf(a, 2).forEach(b::add); return b.n }", 4, "7")]
  // An overload chosen by the function type expected.
  [TestCase("fun p(x: Int): Int = x + 1\nfun p(x: Int, y: Int): Int = x - y\nfun f(a: Int): Int { val g: (Int, Int) -> Int = ::p; val h: (Int) -> Int = ::p; return g(a, 1) * 100 + h(a) }", 5, "406")]
  [TestCase("fun p(x: Int): Int = 1\nfun p(x: Long): Int = 2\nfun f(a: Int): Int { val g: (Long) -> Int = ::p; return g(a.toLong()) }", 5, "2")]
  // A property of the file, and one of a class reached through this.
  [TestCase("val bias = 7\nfun f(a: Int): Int { val g = ::bias; return g() + a }", 1, "8")]
  [TestCase("class C(val n: Int) {\n  fun get(): Int { val g = ::n; return g() }\n}\nfun f(a: Int): Int = C(a).get()", 6, "6")]
  [TestCase("class C(val n: Int) {\n  fun add(x: Int): Int = x + n\n  fun all(x: Int): Int = listOf(x, 1).map(::add).sumOf { it }\n}\nfun f(a: Int): Int = C(a).all(2)", 10, "23")]
  // A constructor, of the file and nested.
  [TestCase(Gauge + "fun f(a: Int): Int { val g = ::Gauge; return g(a).read() }", 8, "8")]
  [TestCase("class O {\n  class I(val x: Int)\n}\nfun f(a: Int): Int { val g = O::I; return g(a).x }", 8, "8")]
  [TestCase(Gauge + "fun f(a: Int): String = listOf(1, a).map(::Gauge).map(Gauge::read).toString()", 3, "[1, 3]")]
  // Objects: a function and a property.
  [TestCase("object T {\n  val k = 4\n  fun d(x: Int): Int = x * 2\n}\nfun f(a: Int): Int { val g = T::d; val h = T::k; return g(a) + h() }", 3, "10")]
  // Unbound: the receiver first.
  [TestCase(Gauge + "fun f(a: Int): Int { val g = Gauge::scaled; val h: (Gauge) -> Int = Gauge::read; return g(Gauge(a), 3) + h(Gauge(1)) }", 2, "7")]
  [TestCase(Gauge + "fun f(a: Int): Int { val g = Gauge::level; return g(Gauge(a)) }", 2, "2")]
  [TestCase("class C(val n: Int) {\n  fun m(receiver: Int): Int = receiver + n\n}\nfun f(a: Int): Int { val g = C::m; return g(C(a), 1) }", 2, "3")]
  // Bound: the receiver evaluated where the reference stands.
  [TestCase(Gauge + "fun f(a: Int): Int { var c = Gauge(1); val r = c::read; c = Gauge(a); return r() * 10 + c.read() }", 2, "12")]
  [TestCase(Gauge + "fun f(a: Int): Int { val c = Gauge(1); val r = c::read; c.level = a; return r() }", 5, "5")]
  [TestCase(Gauge + "fun f(a: Int): Int { val r = Gauge(a)::level; return r() }", 5, "5")]
  [TestCase(Gauge + "fun f(a: Int): Int { val c = Gauge(a); return listOf(1, 2).sumOf(c::scaled) }", 5, "15")]
  [TestCase("class C(val n: Int) {\n  fun m(x: Int): Int = x * n\n  fun g(x: Int): Int { val h = this::m; return h(x) }\n}\nfun f(a: Int): Int = C(a).g(3)", 5, "15")]
  // A reference beside a lambda is no lambda of the library: the function takes a value.
  [TestCase("fun sq(x: Int): Int = x * x\nfun pick(g: (Int) -> Int, h: (Int) -> Int): Int = g(1) + h(2)\nfun f(a: Int): Int = pick(::sq, ::sq)", 0, "5")]
  public void References_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // Class literals: simpleName of a class, an object, an enum class and an instance.
  [TestCase(Gauge + "fun f(a: Int): String = Gauge::class.simpleName!!", 0, "Gauge")]
  [TestCase("object T\nfun f(a: Int): String = T::class.simpleName!!", 0, "T")]
  [TestCase("enum class E { A }\nfun f(a: Int): String = E::class.simpleName!!", 0, "E")]
  [TestCase(Gauge + "fun f(a: Int): String { val g = Gauge(a); return g::class.simpleName!! }", 0, "Gauge")]
  [TestCase(Gauge + "fun f(a: Int): String = Gauge(a)::class.simpleName!!", 0, "Gauge")]
  public void ClassNames_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f(): Int { val g = ::nothing; return 1 }", "PLY1630")]
  [TestCase("object T\nfun f(): Int { val g = ::T; return 1 }", "PLY1630")]
  [TestCase("object T\nfun f(): Int { val g = T::nothing; return 1 }", "PLY1630")]
  [TestCase("fun f(): Int { val g = Int::plus; return 1 }", "PLY1630")]
  [TestCase("fun f(): Int { val g = String::length; return 1 }", "PLY1630")]
  [TestCase("fun f(a: Int): Int { val g = a::toString; return 1 }", "PLY1630")]
  [TestCase(Gauge + "fun f(): Int { val g = Gauge(1)::nothing; return 1 }", "PLY1630")]
  [TestCase("fun p(x: Int): Int = 1\nfun p(x: Long): Int = 2\nfun f(): Int { val g = ::p; return 1 }", "PLY1630")]
  [TestCase("fun p(x: Int): Int = 1\nfun f(): Int { val g: (Int, Int) -> Int = ::p; return 1 }", "PLY1630")]
  [TestCase(Gauge + "fun f(): Int { val g = Gauge::class; return 1 }", "PLY1640")]
  [TestCase(Gauge + "fun f(): Int { val g = Gauge::class.java; return 1 }", "PLY1640")]
  [TestCase("fun f(a: Int): String = a::class.simpleName!!", "PLY1640")]
  [TestCase("fun f(): Int { val g = ::class; return 1 }", "PLY1640")]
  [TestCase("fun f(): String = ::class.simpleName!!", "PLY1640")]
  public void UseOutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }

}
