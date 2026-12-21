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
