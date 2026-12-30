using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Extension functions and properties in the Kotlin frontend (#2368): what a snippet computes in the
/// interpreter, and the uses outside the subset refused with the code of their family. The fixture
/// <c>Extensions.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinExtensionsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Range = "class R(val start: Int, val end: Int) {\n  fun size(): Int = end - start\n}\n";

  // Extensions of the module's classes: the receiver's members seen without it, this, overloads, defaults.
  [TestCase(Range + "fun R.mid(): Int = (start + end) / 2\nfun f(a: Int): Int = R(a, 10).mid()", 4, "7")]
  [TestCase(Range + "fun R.shifted(by: Int = 1): R = R(start + by, end + by)\nfun f(a: Int): Int = R(0, 5).shifted(a).start + R(0, 5).shifted().end", 3, "9")]
  [TestCase(Range + "fun R.twice(): Int = size() * 2\nfun f(a: Int): Int = R(a, 10).twice()", 4, "12")]
  [TestCase(Range + "fun R.same(other: R): Boolean = this.start == other.start && end == other.end\nfun f(a: Int): Boolean = R(a, 2).same(R(1, 2))", 1, "true")]
  [TestCase(Range + "val R.length: Int get() = end - start\nfun f(a: Int): Int = R(a, 10).length", 3, "7")]
  [TestCase(Range + "val R.empty: Boolean\n  get() {\n    return start >= end\n  }\nfun f(a: Int): Boolean = R(a, 10).empty", 11, "true")]
  [TestCase(Range + "fun R.size(): Int = -1\nfun f(a: Int): Int = R(a, 10).size()", 4, "6")]
  [TestCase(Range + "fun R.a(): Int = b() + 1\nfun R.b(): Int = start\nfun f(a: Int): Int = R(a, 10).a()", 4, "5")]
  [TestCase(Range + "object O {\n  private fun R.wide(): Int = end - start + pad\n  private val pad = 100\n  fun g(r: R): Int = r.wide()\n}\nfun f(a: Int): Int = O.g(R(a, 10))", 4, "106")]
  [TestCase(Range + "fun R?.orZero(): Int = this?.start ?: 0\nfun f(a: Int): Int { val r: R? = if (a > 0) R(a, 9) else null\n  return r.orZero() }", 0, "0")]
  [TestCase(Range + "fun R?.orZero(): Int = this?.start ?: 0\nfun f(a: Int): Int = R(a, 9).orZero()", 5, "5")]
  [TestCase(Range + "fun R.mid(): Int = (start + end) / 2\nfun f(a: Int): Int { val r: R? = if (a > 0) R(a, 9) else null\n  return r?.mid() ?: -1 }", 0, "-1")]
  [TestCase("interface S {\n  val n: Int\n}\nclass Q(override val n: Int) : S\nfun S.double(): Int = n * 2\nfun f(a: Int): Int = Q(a).double()", 4, "8")]
  [TestCase("enum class E { A, B }\nfun E.next(): E = if (this == E.A) E.B else E.A\nfun f(a: Int): Int = (if (a > 0) E.A else E.B).next().ordinal", 1, "1")]
  // One name for receivers of several types and for several parameter lists; the extension of a base class or its nullable type.
  [TestCase("fun Int.d(): Int = this * 2\nfun String.d(): Int = length\nfun f(a: Int): Int = a.d() + \"abc\".d()", 1, "5")]
  [TestCase("fun Int.p(): Int = this\nfun Int.p(k: Int): Int = this + k\nfun f(a: Int): Int = a.p() + a.p(10)", 1, "12")]
  [TestCase("open class B(val k: Int)\nclass D(k: Int) : B(k)\nfun B.twice(): Int = k * 2\nfun f(a: Int): Int = D(a).twice()", 3, "6")]
  [TestCase("open class B(val k: Int)\nclass D(k: Int) : B(k)\nfun B?.orZero(): Int = this?.k ?: 0\nfun f(a: Int): Int = D(a).orZero()", 3, "3")]
  // Extensions of the library's types: the receiver's members seen without it.
  [TestCase("fun String.shout(): String = substring(1) + \"!\"\nfun f(a: Int): String = \"hey\".shout()", 0, "ey!")]
  [TestCase("fun String.twice(): String = this + this\nfun f(a: Int): String = \"ab\".twice()", 0, "abab")]
  [TestCase("val String.half: Int get() = length / 2\nfun f(a: Int): Int = \"abcdef\".half + a", 1, "4")]
  [TestCase("fun Int.squared(): Int = this * this\nfun f(a: Int): Int = a.squared() + 1.squared()", 3, "10")]
  [TestCase("fun Int.clamped(low: Int, high: Int): Int = coerceIn(low, high)\nfun f(a: Int): Int = a.clamped(0, 10)", 42, "10")]
  [TestCase("fun List<Int>.total(): Int = sumOf { it }\nfun f(a: Int): Int = listOf(a, 2, 3).total()", 1, "6")]
  [TestCase("fun String?.orBlank(): String = this ?: \"\"\nfun f(a: Int): Int { val s: String? = if (a > 0) \"abc\" else null\n  return s.orBlank().length }", 1, "3")]
  [TestCase("fun String?.orBlank(): String = this ?: \"\"\nfun f(a: Int): Int { val s: String? = if (a > 0) \"abc\" else null\n  return s.orBlank().length }", 0, "0")]
  // A result inferred from the expression: a constructor call, a string, a truth value.
  [TestCase(Range + "fun R.moved() = R(start + 1, end + 1)\nfun f(a: Int): Int = R(a, 5).moved().start", 1, "2")]
  [TestCase("fun name() = \"n\"\nfun yes() = true\nfun f(a: Int): String = name() + yes()", 0, "ntrue")]
  [TestCase("object Snippet {\n  private fun Int.d(): Int = this * 2\n  fun g(a: Int): Int = a.d()\n}\nfun f(a: Int): Int = Snippet.g(a)", 4, "8")]
  public void Extensions_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // In the body of an extension the receiver has a name before the file and an object have it (#4301).
  [TestCase("val size = 99\nfun List<Int>.a(): Int = size\nfun go(): Int = listOf(1, 2).a()", "2")]
  [TestCase("object O { val length = 5; fun String.b(): Int = length; fun run() = \"abc\".b() }\nfun go(): Int = O.run()", "3")]
  [TestCase("fun trim(): String = \"file\"\nfun String.b(): String = trim()\nfun go(): String = \" x \".b()", "x")]
  [TestCase("class R(val q: Int)\nfun g(): Int = 1\nfun R.g(): Int = 2\nfun R.t(): Int = g()\nfun go(): Int = R(1).t()", "2")]
  [TestCase("open class A; class B : A()\nfun A.g(): Int = 1\nfun B.g(): Int = 2\nfun go(): Int = B().g() * 10 + A().g()", "21")]
  [TestCase("fun Char.s(): String = \"$this\"\nfun go(): String = 'a'.s()", "a")]
  [TestCase("class R(val q: Int)\nfun R.g(a: Int = q, b: Int = a * 10): Int = a * 1000 + b + q\nfun go(): Int = R(5).g()", "5055")]
  [TestCase("fun Int.h(a: Int = this + 1): Int = a\nfun go(): Int = 5.h()", "6")]
  public void TheReceiver_IsAskedBeforeWhatIsAroundTheExtension(string source, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("go", [])), Is.EqualTo(expected));

  [TestCase("interface C {\n  fun String.f(): Int = 1\n}", "PLY1640")]
  [TestCase("class C {\n  val String.p: Int get() = 1\n}", "PLY1640")]
  [TestCase("interface I {\n  val String.p: Int get() = 1\n}", "PLY1640")]
  [TestCase("var String.p: Int\n  get() = 1\n  set(value) { }", "PLY1630")]
  [TestCase("val String.p: Int", "PLY1630")]
  [TestCase("val String.p\n  get() {\n    return 1\n  }", "PLY1630")]
  [TestCase("fun Int.f(): Int = 1\nfun Int.f(): Int = 2", "PLY1630")]
  [TestCase("fun String.f(): Int = nothing", "PLY1630")]
  [TestCase("fun Int.f(): Int = 1\nfun g(): Int = \"a\".f()", "PLY1620")]
  [TestCase("abstract class A\nfun f() = A()", "PLY1640")]
  [TestCase("class R\nfun Int.d(): Int = 1\nfun g(): Int = R().d()", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  [Test]
  public void AnExtension_IsAFunctionOfTheModuleThatTakesTheReceiverFirst() {
    var module = Import("fun String.twice(): String = this + this");
    var function = module.Functions.Single();
    Assert.That((function.Name, function.Parameters.Select(parameter => parameter.Type).ToArray()), Is.EqualTo(("String.twice", new[] { IrType.String })));
  }

}
