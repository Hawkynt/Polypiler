using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The result types of expression bodies and local functions in the Kotlin frontend (#2542): what a
/// snippet computes in the interpreter, and what is refused with the code of its family. The fixture
/// <c>LocalFunctions.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinLocalFunctionsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // The result of an expression body: Int, Long, Float, Double, Boolean, String, a class, a list; a
  // chain declared in reverse order; private, of an object, of a class, an override, an extension.
  [TestCase("private fun pavg(a: Int, b: Int) = (a + b + 1) shr 1\nfun f(a: Int): Int = pavg(a, 4)", 5, "5")]
  [TestCase("fun g(a: Int) = a.toLong() * 3_000_000_000L\nfun f(a: Int): Long = g(a)", 2, "6000000000")]
  [TestCase("fun lerp(a: Float, b: Float, t: Float) = a + (b - a) * t\nfun f(a: Int): Float = lerp(0f, a.toFloat(), 0.5f)", 3, "f:3ff8000000000000")]
  [TestCase("fun half(a: Int) = a / 2.0\nfun f(a: Int): Double = half(a)", 3, "f:3ff8000000000000")]
  [TestCase("fun even(a: Int) = a % 2 == 0\nfun f(a: Int): Boolean = even(a)", 4, "true")]
  [TestCase("fun name(a: Int) = \"n\" + a\nfun f(a: Int): String = name(a)", 4, "n4")]
  [TestCase("fun f(a: Int): Int = second(a) + 1\nfun second(a: Int) = first(a) * 2\nfun first(a: Int) = a + 1", 2, "7")]
  [TestCase("object M {\n  fun twice(a: Int) = a * 2\n}\nfun f(a: Int): Int = M.twice(a)", 4, "8")]
  [TestCase("class B(val w: Int) {\n  fun area() = w * w\n}\nfun f(a: Int): Int = B(a).area()", 3, "9")]
  [TestCase("open class B(val w: Int) {\n  open fun area() = w\n}\nclass C(w: Int) : B(w) {\n  override fun area() = w * 10\n}\nfun f(a: Int): Int { val b: B = C(a)\n  return b.area() }", 3, "30")]
  [TestCase("fun Int.squared() = this * this\nfun f(a: Int): Int = a.squared()", 3, "9")]
  [TestCase("fun pick(a: Int) = if (a > 0) listOf(a) else listOf()\nfun f(a: Int): Int = pick(a).size", 3, "1")]
  [TestCase("fun gone() = show(false)\nfun show(on: Boolean): Int = if (on) 1 else 0\nfun f(a: Int): Int = gone() + a", 3, "3")]
  // Local functions: block and expression bodies, a parameter and a val read, a var read when called,
  // a default, a trailing lambda, recursion, one calling another declared before it.
  [TestCase("fun f(k: Int): Int {\n  fun times(x: Int) = x * k\n  return times(3) + times(4)\n}", 2, "14")]
  [TestCase("fun f(a: Int): Int {\n  val base = a * 10\n  fun plus(x: Int): Int {\n    return base + x\n  }\n  return plus(1) + plus(2)\n}", 1, "23")]
  [TestCase("fun f(a: Int): Int {\n  var n = a\n  fun read() = n\n  n += 5\n  return read()\n}", 1, "6")]
  [TestCase("fun f(a: Int): Int {\n  fun step(x: Int, by: Int = 2) = x + by\n  return step(a) * 10 + step(a, by = 5)\n}", 1, "36")]
  [TestCase("fun f(a: Int): Int {\n  fun apply(x: Int, g: (Int) -> Int) = g(x)\n  return apply(a) { it * 3 }\n}", 4, "12")]
  [TestCase("fun f(a: Int): Int {\n  fun fact(n: Int): Int = if (n <= 1) 1 else n * fact(n - 1)\n  return fact(a)\n}", 5, "120")]
  [TestCase("fun f(a: Int): Int {\n  val k = 2\n  fun sum(n: Int): Int = if (n == 0) 0 else n * k + sum(n - 1)\n  return sum(a)\n}", 3, "12")]
  [TestCase("fun f(a: Int): Int {\n  fun one() = 1\n  fun two() = one() + one()\n  return two() + a\n}", 3, "5")]
  [TestCase("fun f(a: Int): Int {\n  fun g() = a\n  return listOf(1, 2).sumOf { g() + it }\n}", 3, "9")]
  [TestCase("fun f(a: Int): Int {\n  fun g() = 1\n  return if (a > 0) {\n    fun g() = 2\n    g()\n  } else g()\n}", 3, "2")]
  [TestCase("fun h(a: Int): Int {\n  fun g() = a + 1\n  return g()\n}\nfun f(a: Int): Int {\n  fun g() = a * 2\n  return g() + h(a)\n}", 3, "10")]
  [TestCase("object O {\n  fun run(a: Int): Int {\n    fun inner() = a + 1\n    return inner()\n  }\n}\nfun f(a: Int): Int = O.run(a)", 3, "4")]
  [TestCase("fun f(a: Int): Int {\n  val k = a + 1\n  fun base() = k\n  fun twice() = base() * 2\n  return twice()\n}", 3, "8")]
  [TestCase("fun f(a: Int): Int {\n  fun base(x: Int) = x + a\n  fun twice(b: Int) = base(b) * 2\n  return twice(1)\n}", 3, "8")]
  [TestCase("fun f(a: Int): Int = listOf(a, 2).sumOf {\n  fun g() = it * 10\n  g()\n}", 3, "50")]
  // Two array initializers of one function, each with its own it, in an inferred expression body.
  [TestCase("private fun squares(n: Int) = IntArray(n) { it * it }[n - 1] + IntArray(n) { it }[n - 1]\nfun f(a: Int): Int = squares(a)", 3, "6")]
  public void Inference_AndLocalFunctions_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun g(n: Int) = if (n == 0) 0 else g(n - 1)\nfun f(): Int = g(1)", "PLY1630")]
  [TestCase("fun g(n: Int) = h(n)\nfun h(n: Int) = g(n)\nfun f(): Int = g(1)", "PLY1630")]
  [TestCase("fun f(a: Int): Int {\n  var n = a\n  fun bump() {\n    n += 1\n  }\n  bump()\n  return n\n}", "PLY1630")]
  [TestCase("fun f(a: Int): Int {\n  var n = a\n  fun bump() {\n    n++\n  }\n  bump()\n  return n\n}", "PLY1630")]
  [TestCase("fun f(a: Int): Int {\n  var n = a\n  fun bump() {\n    --n\n  }\n  bump()\n  return n\n}", "PLY1630")]
  [TestCase("fun f(a: Int): Int {\n  fun Int.twice() = this * 2\n  return a.twice()\n}", "PLY1630")]
  [TestCase("class C(val k: Int) {\n  fun m(): Int {\n    fun g() = k\n    return g()\n  }\n}\nfun f(): Int = C(1).m()", "PLY1630")]
  [TestCase("fun f(a: Int): Int {\n  fun g(x: Int) = x\n  return g(a, a)\n}", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  [Test]
  public void ALocalFunction_IsAFunctionOfTheModuleNamedAfterBoth() {
    var module = Import("fun outer(k: Int): Int {\n  fun times(x: Int) = x * k\n  return times(3)\n}");
    var local = module.Functions.Single(function => function.Name == "outer_times");
    Assert.Multiple(() => {
      Assert.That(local.IsPublic, Is.False);
      Assert.That(local.Parameters.Select(parameter => parameter.Name), Is.EqualTo(new[] { "x", "k" }));
      Assert.That(local.ReturnType, Is.EqualTo(IrType.I32));
    });
  }

}
