using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>vararg</c> parameters and spread arguments in the Kotlin frontend (#2543): what a snippet
/// computes in the interpreter, and what is refused with the code of its family. The fixture
/// <c>Varargs.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinVarargsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Sum = "fun sum(vararg v: Int): Int {\n  var s = 0\n  for (x in v) s += x\n  return s\n}\n";

  // None, one and many arguments; a spread alone, mixed with values, two spreads, an empty spread.
  [TestCase(Sum + "fun f(a: Int): Int = sum()", 3, "0")]
  [TestCase("fun g(vararg ps: String): Int = ps.size\nfun f(a: Int): Int = g() + g(\"x\", \"y\")", 3, "2")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(a)", 3, "3")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(1, 2, a)", 3, "6")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(*intArrayOf(a, 4))", 3, "7")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(1, *intArrayOf(a, 4), 10)", 3, "18")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(*intArrayOf(a), *intArrayOf(5, 6))", 3, "14")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(*IntArray(0), a)", 3, "3")]
  // The parameter in front of, between and behind others; named arguments after it.
  [TestCase("fun g(k: Int, vararg v: Int): Int = k * v.size\nfun f(a: Int): Int = g(a, 7, 8, 9)", 2, "6")]
  [TestCase("fun g(vararg v: Int, k: Int): Int = k * v.size\nfun f(a: Int): Int = g(7, 8, k = a)", 2, "4")]
  [TestCase("fun g(vararg v: Int, k: Int = 10): Int = k + v.size\nfun f(a: Int): Int = g(7, 8, a)", 2, "13")]
  [TestCase("fun g(k: Int, vararg v: Int): Int = k * 10 + v.size\nfun f(a: Int): Int = g(v = *intArrayOf(1, 2), k = a)", 2, "22")]
  // Element types: Long, Double, String; the size and an element of the array.
  [TestCase("fun g(vararg v: Long): Long = v[v.size - 1]\nfun f(a: Int): Long = g(1L, a.toLong() * 3_000_000_000L)", 2, "6000000000")]
  [TestCase("fun g(vararg v: Double): Int = v.size\nfun f(a: Int): Int = g(1.0, 2.5, a.toDouble())", 2, "3")]
  [TestCase("fun g(vararg keys: String): String {\n  var s = \"\"\n  for (k in keys) s += k\n  return s\n}\nfun f(a: Int): String = g(\"x\", \"y$a\")", 2, "xy2")]
  // A spread copies: the callee writes its own array.
  [TestCase("fun zero(vararg v: Int) {\n  v[0] = 0\n}\nfun f(a: Int): Int {\n  val values = intArrayOf(a)\n  zero(*values)\n  return values[0]\n}", 5, "5")]
  // The arguments are evaluated in the order they stand.
  [TestCase("var log = \"\"\nfun t(x: Int): Int {\n  log += x\n  return x\n}\nfun g(vararg v: Int, k: Int): Int = v.size + k\nfun f(a: Int): String {\n  g(t(1), *intArrayOf(t(2)), t(3), k = t(a))\n  return log\n}", 4, "1234")]
  // A vararg of a member of an object.
  [TestCase("object O {\n  fun count(vararg v: Int): Int = v.size\n}\nfun f(a: Int): Int = O.count(a, a)", 4, "2")]
  public void Varargs_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun g(vararg a: Int, vararg b: Int) { }", "PLY1600")]
  [TestCase("class P(val x: Int)\nfun g(vararg ps: P): Int = ps.size", "PLY1640")]
  [TestCase("fun g(vararg ps: Int?): Int = ps.size", "PLY1640")]
  [TestCase("fun g(vararg ps: String): Int = ps.size\nfun h(vararg ps: String): Int = g(*ps)", "PLY1640")]
  [TestCase("fun g(k: Int) { }\nfun f() { g(*intArrayOf(1)) }", "PLY1630")]
  [TestCase(Sum + "fun f(): Int = sum(*listOf(1))", "PLY1630")]
  [TestCase(Sum + "fun f(): Int = sum(*longArrayOf(1L))", "PLY1630")]
  [TestCase(Sum + "fun f(): Int = sum(\"x\")", "PLY1601")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  [Test]
  public void AVarargParameter_IsAnArray() {
    var module = Import(Sum);
    Assert.That(module.Functions.Single(function => function.Name == "sum").Parameters.Single().Type, Is.EqualTo(IrType.Array(IrType.I32)));
  }

}
