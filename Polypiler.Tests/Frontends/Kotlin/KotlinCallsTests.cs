using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Trailing commas and named arguments of the Kotlin frontend (#2346): what a snippet computes in the
/// interpreter - named arguments evaluated in the order they stand in, defaults lowered where their
/// function is declared - and every call outside the subset refused with the code of its family. The
/// fixture <c>Calls.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinCallsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  [TestCase("fun g(a: Int, b: Int = 2): Int = a * 10 + b\nfun f(a: Int): Int = g(b = a, a = 1)", 3, "13")]
  [TestCase("fun g(a: Int, b: Int = 2): Int = a * 10 + b\nfun f(a: Int): Int = g(a = a)", 3, "32")]
  [TestCase("fun g(a: Int, b: Int): Int = a - b\nfun f(a: Int): Int = g(a = a, 1)", 5, "4")]
  [TestCase("fun g(\n  a: Int,\n): Int = a\nfun f(a: Int): Int = g(\n  a,\n)", 7, "7")]
  [TestCase("fun g(a: Int, b: Int = a * 2): Int = b\nfun f(a: Int): Int = g(a)", 4, "8")]
  [TestCase("fun g(a: Int, b: Int = a * 2): Int = b\nfun f(a: Int): Int = g(a + 1)", 4, "10")]
  [TestCase("object O { private const val K = 5; fun g(a: Int = K): Int = a }\nfun f(a: Int): Int = O.g() + a", 1, "6")]
  [TestCase("class C(val n: Int) { fun g(a: Int = n): Int = a }\nfun f(a: Int): Int = C(a).g()", 9, "9")]
  [TestCase("var calls = 0\nclass C(val n: Int) { fun g(a: Int, b: Int = n): Int = a * 10 + b }\nfun make(n: Int): C { calls++; return C(n) }\nfun f(a: Int): Int { calls = 0; val r = make(a).g(a = 1); return r * 10 + calls }", 2, "121")]
  [TestCase("var n = 0\nfun next(): Int { n++; return n }\nfun g(a: Int, b: Int): Int = a * 10 + b\nfun f(a: Int): Int { n = a; return g(b = next(), a = next()) }", 0, "21")]
  [TestCase("class C { fun g(x: Int = 1, y: Int = 2): Int = x - y }\nfun f(a: Int): Int = C().g(y = a)", 5, "-4")]
  [TestCase("class C(val w: Int, val h: Int = w) { fun area(): Int = w * h }\nfun f(a: Int): Int = C(h = 2, w = a).area() + C(a).area()", 3, "15")]
  [TestCase("fun g(a: Int): Int = a\nfun g(a: Long, b: Int = 1): Long = a + b\nfun f(a: Int): Long = g(a = a.toLong())", 3, "4")]
  public void NamedArguments_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun g(a: Int): Int = a\nfun f(): Int = g(b = 1)", "PLY1630")]
  [TestCase("fun g(a: Int): Int = a\nfun f(): Int = g(a = 1, a = 2)", "PLY1630")]
  [TestCase("fun g(a: Int, b: Int): Int = a\nfun f(): Int = g(b = 1, 2)", "PLY1630")]
  [TestCase("fun g(a: Int, b: Int): Int = a\nfun f(): Int = g(b = 1)", "PLY1630")]
  [TestCase("fun g(a: Int): Int = a\nfun g(a: Long): Long = a\nfun f(): Int = g(c = 1)", "PLY1630")]
  [TestCase("fun f(a: Int): Int = a.coerceIn(minimumValue = 0, maximumValue = 1)", "PLY1630")]
  [TestCase("fun f(a: Int): Int = maxOf(a = 1, b = 2)", "PLY1630")]
  [TestCase("fun g(a: Int): Int = a\nfun f(): Int = g(1,,)", "PLY1600")]
  [TestCase("fun g(,): Int = 1", "PLY1600")]
  public void Call_OutsideTheSubset_IsRefusedWithTheCodeOfItsFamily(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }

}
