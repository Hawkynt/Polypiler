using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Nullable types of the Kotlin frontend (#2363): what a snippet computes in the interpreter and the
/// uses outside the subset, refused with the code of their family. The fixture <c>Nullable.kt</c>
/// holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinNullableTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Parse = "fun p(a: Int): Int? = if (a < 0) null else a\n";

  [TestCase(Parse + "fun f(a: Int): Int = p(a) ?: 7", -1, "7")]
  [TestCase(Parse + "fun f(a: Int): Int = p(a) ?: 7", 3, "3")]
  [TestCase(Parse + "fun f(a: Int): Int = p(a)!!", -1, "trap: null reference")]
  [TestCase(Parse + "fun f(a: Int): Int = p(a) ?: throw IllegalArgumentException(\"x\")", -1, "trap: argument out of range")]
  [TestCase(Parse + "fun f(a: Int): Int { val x = p(a) ?: return 9; return x + 1 }", -1, "9")]
  [TestCase(Parse + "fun f(a: Int): Int { val x = p(a) ?: return 9; return x + 1 }", 1, "2")]
  [TestCase(Parse + "fun f(a: Int): Int { val x = p(a); if (x == null) return 0; return x * 2 }", 4, "8")]
  [TestCase(Parse + "fun f(a: Int): Boolean = p(a) == null", -3, "true")]
  [TestCase(Parse + "fun f(a: Int): Boolean = null != p(a)", -3, "false")]
  [TestCase(Parse + "fun f(a: Int): Boolean = p(a) == p(a - 5)", -1, "true")]
  [TestCase(Parse + "fun f(a: Int): Boolean = p(a) == p(a - 5)", 2, "false")]
  [TestCase(Parse + "fun f(a: Int): Boolean = p(a) == p(a - 5)", 7, "false")]
  [TestCase(Parse + "fun f(a: Int): Boolean = p(a) == p(a - 5)", 6, "false")]
  [TestCase(Parse + "fun f(a: Int): Boolean = p(a) == 3", 3, "true")]
  [TestCase(Parse + "fun f(a: Int): Boolean = 3 == p(a)", -3, "false")]
  [TestCase(Parse + "fun f(a: Int): Boolean = 3 != p(a)", 3, "false")]
  [TestCase(Parse + "fun f(a: Int): String = \"${p(a)}\"", -1, "null")]
  [TestCase(Parse + "fun f(a: Int): String = \"v\" + p(a)", 5, "v5")]
  [TestCase(Parse + "fun f(a: Int): Int { var x: Int? = null; if (a > 0) x = a; return (x?.toLong() ?: 0L).toInt() + 1 }", 2, "3")]
  [TestCase("fun f(a: Int): Int { val s: String? = if (a > 0) \"abc\" else null; return s?.length ?: -1 }", 0, "-1")]
  [TestCase("fun f(a: Int): Int { val s = if (a > 0) null else \"ab\"; return s?.length ?: -1 }", 0, "2")]
  [TestCase("fun f(a: Int): Int { val c: Char? = if (a > 0) 'b' else null; return (c ?: 'a').code }", 1, "98")]
  [TestCase("fun f(a: Int): Double { val d: Double? = if (a > 0) 1.5 else null; return d!! * 2.0 }", 1, "3")]
  [TestCase("fun f(a: Int): Boolean { val d: Double? = if (a > 0) Double.NaN else null; return d == d }", 1, "false")]
  [TestCase("class N(val v: Int, val n: N?)\nfun f(a: Int): Int = N(1, if (a > 0) N(2, null) else null).n?.n?.v ?: -5", 1, "-5")]
  [TestCase("class N(var v: Int) { fun bump() { v++ } }\nfun f(a: Int): Int { val n: N? = if (a > 0) N(a) else null; n?.bump(); return n?.v ?: 0 }", 3, "4")]
  [TestCase("enum class E { A, B }\nfun f(a: Int): Boolean { val e: E? = if (a > 0) E.B else null; return e == E.B }", 0, "false")]
  [TestCase("fun g(x: Int, y: Int? = null): Int = y ?: x\nfun f(a: Int): Int = g(a) + g(a, 10)", 1, "11")]
  [TestCase("data class P(val s: String?)\nfun f(a: Int): Boolean = P(if (a > 0) \"x\" else null) == P(null)", 0, "true")]
  [TestCase("fun f(a: Int): Int { val x: Int? = a; val y: Long = x!!.toLong(); return y.toInt() }", 4, "4")]
  public void Nullables_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f(): Int { val x = null; return 1 }", "PLY1640")]
  [TestCase("fun f(): Int = null", "PLY1640")]
  [TestCase("fun f(a: Int?, b: Long?): Boolean = (a ?: b) == null", "PLY1640")]
  [TestCase("fun f(a: BooleanArray?): Int = 0", "PLY1620")]
  [TestCase("fun f(a: Int): Int? = a?.inc()", "PLY1601")]
  public void UseOutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }

}
