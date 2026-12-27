using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The generic functions of the file in the Kotlin frontend (#2545), each call specialized for its
/// type arguments: what a snippet computes in the interpreter, and what is refused with the code of
/// its family. The fixture <c>GenericFunctions.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinGenericFunctionsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Id = "fun <T> id(x: T): T = x\n";

  // The type argument inferred from a scalar, a string, an optional, an element of a list; given;
  // two type parameters; named arguments; a lambda typed by the others; recursion; a block body; an
  // inferred result; a bound; two specializations of one function; calls inside a probe.
  [TestCase(Id + "fun f(a: Int): Int = id(a) + 1", 4, "5")]
  [TestCase(Id + "fun f(a: Int): String = id(\"x$a\")", 4, "x4")]
  [TestCase(Id + "fun f(a: Int): Int = id(a) + id(\"abc\").length + id(a.toLong()).toInt()", 2, "7")]
  [TestCase(Id + "fun f(a: Int): Long = id<Long>(a.toLong()) * 3", 2, "6")]
  [TestCase("fun <T> resolve(own: T?, folder: T?, household: T): T = own ?: folder ?: household\nfun f(a: Int): Int {\n  val own: Int? = if (a > 5) a else null\n  val folder: Int? = if (a > 2) 2 else null\n  return resolve(own, folder, 1)\n}", 3, "2")]
  [TestCase("fun <T> resolve(own: T?, folder: T?, household: T): T = own ?: folder ?: household\nfun f(a: Int): Int {\n  val own: Int? = if (a > 5) a else null\n  val folder: Int? = if (a > 2) 2 else null\n  return resolve(own, folder, 1)\n}", 0, "1")]
  [TestCase("fun <T> head(xs: List<T>): T = xs[0]\nfun f(a: Int): Int = head(listOf(a, 2))", 9, "9")]
  [TestCase("fun <T> head(xs: MutableList<T>): T = xs[0]\nfun f(a: Int): String = head(mutableListOf(\"q$a\", \"r\"))", 9, "q9")]
  [TestCase("fun <T> head(xs: List<T>, fallback: T): T = if (xs.isEmpty()) fallback else xs[0]\nfun f(a: Int): Int = head(listOf(a), 0) + head(listOf<Int>(), 1)", 4, "5")]
  [TestCase("fun <A, B> second(a: A, b: B): B = b\nfun f(a: Int): String = second(a, \"s\") + second(b = a, a = \"x\")", 3, "s3")]
  [TestCase("fun <T> twice(x: T, g: (T) -> T): T = g(g(x))\nfun f(a: Int): Int = twice(a) { it * 3 }", 2, "18")]
  [TestCase("fun <T> last(x: T, n: Int): T = if (n <= 0) x else last(x, n - 1)\nfun f(a: Int): Int = last(a, 3)", 7, "7")]
  [TestCase("fun <T> pick(a: T, b: T, first: Boolean): T {\n  val chosen = if (first) a else b\n  return chosen\n}\nfun f(a: Int): Int = pick(a, 10, a > 3)", 4, "4")]
  [TestCase("fun <T> pick(a: T, b: T, first: Boolean) = if (first) a else b\nfun f(a: Int): Int = pick(a, 10, a > 3)", 1, "10")]
  [TestCase("fun <T : Comparable<T>> larger(a: T, b: T): T = if (a > b) a else b\nfun f(a: Int): Int = larger(a, 5)", 8, "8")]
  [TestCase(Id + "fun g(a: Int) = id(a) * 2\nfun f(a: Int): Int = g(a)", 3, "6")]
  [TestCase(Id + "fun h(x: Int): Int = x\nfun h(x: String): Int = x.length\nfun f(a: Int): Int = h(id(a)) + h(id(\"ab\"))", 3, "5")]
  [TestCase("fun <T> orElse(x: T?, y: T): T = x ?: y\nfun f(a: Int): Int = orElse(null, a) + orElse(a, 0)", 3, "6")]
  public void GenericFunctions_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // One specialization for each tuple of type arguments, however often it is called.
  [Test]
  public void Specializations_AreMadeOncePerTypeArguments() {
    var module = Import(Id + "fun f(a: Int): Int = id(a) + id(a + 1) + id(\"x\").length");
    Assert.That(module.Functions.Select(function => function.Name).Where(name => name.StartsWith("id_", StringComparison.Ordinal)).Count(), Is.EqualTo(2));
  }

  [TestCase("fun <T> none(): Int = 1\nfun f(a: Int): Int = none()", "PLY1640")]
  [TestCase("fun <T> two(a: T, b: T): T = a\nfun f(a: Int): Int = two(a, \"x\").length", "PLY1640")]
  [TestCase(Id + "fun f(a: Int): Int = id<Int, Int>(a)", "PLY1630")]
  [TestCase(Id + "fun f(a: Int): Int = id(y = a)", "PLY1640")]
  [TestCase("class C {\n  fun <T> id(x: T): T = x\n}", "PLY1640")]
  [TestCase("object O {\n  fun <T> id(x: T): T = x\n}", "PLY1640")]
  [TestCase("fun <T> T.me(): T = this", "PLY1640")]
  [TestCase("fun <T> all(vararg x: T): Int = 0", "PLY1640")]
  [TestCase("fun <T> g(x: T): T = x\nfun g(x: Int): Int = x", "PLY1640")]
  [TestCase("fun g(x: Int): Int = x\nfun <T> g(x: T): T = x", "PLY1640")]
  [TestCase("fun <T> g(x: T): T = x\nfun <U> g(x: U, y: U): U = x", "PLY1640")]
  [TestCase("fun <T, T> g(x: T): T = x", "PLY1640")]
  [TestCase("fun f(a: Int): Int {\n  fun <T> id(x: T): T = x\n  return id(a)\n}", "PLY1640")]
  [TestCase("fun <T> g(x: T): T\nfun f(a: Int): Int = g(a)", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
