using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>when (val x = e)</c> in the Kotlin frontend (#2554): what a snippet computes in the
/// interpreter, and what is refused. The fixture <c>Control.kt</c> holds the behavior against
/// <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinWhenSubjectTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // As a value, a statement, a return and an initializer of statements; typed and untyped; a switch
  // of constants; is branches that narrow the variable; a subject evaluated once; an outer name the
  // variable shadows only inside the when.
  [TestCase("fun f(a: Int): Int = when (val x = a * 2) {\n  4 -> x + 1\n  else -> x\n}", 2, "5")]
  [TestCase("fun f(a: Int): Int = when (val x = a * 2) {\n  4 -> x + 1\n  else -> x\n}", 3, "6")]
  [TestCase("fun f(a: Int): Long = when (val x: Long = a.toLong()) {\n  in 0L..9L -> x * 10\n  else -> -x\n}", 4, "40")]
  [TestCase("fun f(a: Int): Int {\n  var r = 0\n  when (val x = a % 3) {\n    0 -> r = 10\n    1 -> r = x + 20\n    else -> r = x + 30\n  }\n  return r\n}", 7, "21")]
  [TestCase("fun f(a: Int): Int {\n  val r = when (val x = a + 1) {\n    1 -> {\n      val y = x * 5\n      y + 1\n    }\n    else -> x\n  }\n  return r\n}", 0, "6")]
  [TestCase("fun f(a: Int): Int {\n  when (val x = a - 1) {\n    0 -> return 100\n    else -> return x\n  }\n}", 5, "4")]
  [TestCase("open class S\nclass A(val n: Int) : S()\nclass B : S()\nfun pick(a: Int): S = if (a > 0) A(a) else B()\nfun f(a: Int): Int = when (val s = pick(a)) {\n  is A -> s.n\n  else -> -1\n}", 3, "3")]
  [TestCase("open class S\nclass A(val n: Int) : S()\nclass B : S()\nfun pick(a: Int): S = if (a > 0) A(a) else B()\nfun f(a: Int): Int {\n  when (val s = pick(a)) {\n    is A -> return s.n\n    else -> return -1\n  }\n}", 0, "-1")]
  [TestCase("var calls = 0\nfun next(): Int {\n  calls++\n  return calls\n}\nfun f(a: Int): Int = when (val x = next()) {\n  5 -> 0\n  6 -> 1\n  else -> x * 10 + calls\n}", 0, "11")]
  [TestCase("fun f(a: Int): Int {\n  val x = 7\n  val y = when (val x = a) {\n    0 -> x\n    else -> x * 2\n  }\n  return x * 100 + y\n}", 3, "706")]
  [TestCase("fun f(a: Int): String = when (val c = 'a' + a) {\n  'c' -> \"see $c\"\n  else -> \"$c\"\n}", 2, "see c")]
  public void WhenSubjectVariables_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A when that is a value of one expression per branch, as an element store or an argument, is
  // exhaustive without an else over every entry of an enum or every subtype of a sealed hierarchy
  // (#2593); a branch's is narrows the subject in that branch.
  private const string Method = "enum class M { A, B, C }\nfun m(a: Int): M = M.values()[a % 3]\n";
  private const string Shape = "sealed interface S\nclass Sq(val side: Int) : S\nclass Re(val w: Int, val h: Int) : S\ndata object No : S\nfun s(a: Int): S = when (a % 3) {\n  0 -> Sq(a)\n  1 -> Re(a, 2)\n  else -> No\n}\n";

  [TestCase(Method + "fun f(a: Int): Int {\n  val out = IntArray(1)\n  out[0] = when (m(a)) {\n    M.A -> 10\n    M.B -> 20\n    M.C -> 30\n  }\n  return out[0]\n}", 4, "20")]
  [TestCase(Method + "fun g(x: Int): Int = x + 1\nfun f(a: Int): Int = g(when (m(a)) {\n  M.A -> 10\n  M.B -> 20\n  M.C -> 30\n})", 2, "31")]
  [TestCase(Method + "fun f(a: Int): Int = g(m(a))\nfun g(x: M): Int = 1 + when (x) {\n  M.A, M.B -> 1\n  M.C -> 2\n}", 0, "2")]
  [TestCase(Shape + "fun f(a: Int): Int = 1 + when (val v = s(a)) {\n  is Sq -> v.side\n  is Re -> v.w * v.h\n  No -> -1\n}", 4, "9")]
  [TestCase(Shape + "fun f(a: Int): Int = 1 + when (val v = s(a)) {\n  is Sq -> v.side\n  No -> -1\n  is Re -> v.w * v.h\n}", 3, "4")]
  [TestCase(Shape + "fun f(a: Int): Int = 1 + when (val v = s(a)) {\n  is Sq -> v.side\n  No -> -1\n  is Re -> v.w * v.h\n}", 5, "0")]
  public void AWhenValue_OverEveryCase_NeedsNoElse(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("enum class M { A, B, C }\nfun f(x: M): Int = 1 + when (x) {\n  M.A -> 1\n  M.B -> 2\n}", "PLY1610")]
  [TestCase("fun f(a: Int): Int = 1 + when (a) {\n  1 -> 1\n  2 -> 2\n}", "PLY1610")]
  public void AWhenValue_ThatMissesACase_NeedsAnElse(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
  }

  [TestCase("fun f(a: Int): Int {\n  when (val x = a) {\n    else -> {}\n  }\n  return x\n}", "PLY1630")]
  [TestCase("fun f(a: Int): Int = when (val x = a) {\n  1 -> {\n    x = 2\n    x\n  }\n  else -> 0\n}", "PLY1630")]
  [TestCase("fun f(a: Int): Int = when (val x) {\n  else -> 0\n}", "PLY1600")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
