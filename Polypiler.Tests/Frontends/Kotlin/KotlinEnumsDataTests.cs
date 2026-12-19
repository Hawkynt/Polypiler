using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Enum classes, data classes and destructuring declarations of the Kotlin frontend (#2347): what a
/// snippet computes in the interpreter and every use outside the subset refused with the code of its
/// family. The fixtures <c>Enums.kt</c> and <c>DataClasses.kt</c> hold the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinEnumsDataTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string States = "enum class S { A, B, C }\n";

  [TestCase(States + "fun f(a: Int): Int = S.entries[a].ordinal", 2, "2")]
  [TestCase(States + "fun f(a: Int): Int = S.entries[a].ordinal", 3, "trap: index out of range")]
  [TestCase(States + "fun f(a: Int): Int = S.values().size + a", 0, "3")]
  [TestCase(States + "fun f(a: Int): String = S.entries[a].name", 1, "B")]
  [TestCase(States + "fun f(a: Int): String = \"${S.entries[a]}!\"", 0, "A!")]
  [TestCase(States + "fun f(a: Int): Int = S.valueOf(if (a == 0) \"C\" else \"D\").ordinal", 0, "2")]
  [TestCase(States + "fun f(a: Int): Int = S.valueOf(if (a == 0) \"C\" else \"D\").ordinal", 1, "trap: argument out of range")]
  [TestCase(States + "fun f(a: Int): Boolean = S.entries[a] > S.A && S.entries[a] <= S.C", 1, "true")]
  [TestCase(States + "fun f(a: Int): Boolean = S.entries[a] > S.A", 0, "false")]
  [TestCase(States + "fun f(a: Int): Int = when (S.entries[a]) { S.A -> 1\n S.B -> 2\n S.C -> 3 }", 2, "3")]
  [TestCase(States + "fun f(a: Int): Int = when (S.entries[a]) { S.A -> 1\n else -> 9 }", 1, "9")]
  public void Enums_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("enum class S(val k: Int, val t: String = \"d\") { A(1), B(t = \"x\", k = 2), C(3, \"y\"); fun g(x: Int): Int = x * k + ordinal\n fun h(): String = name + t }\nfun f(a: Int): String = \"${S.entries[a].g(10)}\" + S.entries[a].h()", 1, "21Bx")]
  [TestCase("enum class S { A, B; fun other(): S = if (this == A) B else A\n companion object { fun first(): S = A } }\nfun f(a: Int): Int = S.entries[a].other().ordinal + S.first().ordinal", 0, "1")]
  public void EnumMembers_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("data class P(val x: Int, var y: Int)\nfun f(a: Int): Boolean = P(a, 1) == P(a, 1) && P(a, 1) != P(a, 2) && P(a, 1) !== P(a, 1)", 1, "true")]
  [TestCase("data class P(val x: Int, val y: Int = 2)\nfun f(a: Int): Int { val p = P(a); val q = p.copy(y = 5); return p.y * 100 + q.x * 10 + q.y }", 3, "235")]
  [TestCase("data class P(val x: Int, val y: Int)\nfun f(a: Int): Int { val (u, v) = P(a, a + 1); return u * 10 + v + P(a, 0).component1() }", 2, "25")]
  [TestCase("data class P(val x: Int, val y: Int)\nfun f(a: Int): Int { var (_, v) = P(a, a); v++; return v }", 4, "5")]
  [TestCase("data class P(val d: Double)\nfun f(a: Double): Boolean = P(a) == P(a)", double.NaN, "true")]
  [TestCase("data class P(val d: Double)\nfun f(a: Double): Boolean = P(a) == P(-a)", 0.0, "false")]
  [TestCase("data class P(val d: Float)\nfun f(a: Double): Boolean = P(a.toFloat()) == P(a.toFloat())", double.NaN, "true")]
  [TestCase("data class P(val s: String)\nfun f(a: Int): Boolean = P(\"$a\") == P(\"1\")", 1, "true")]
  [TestCase("data class P(val s: String)\nfun f(a: Int): Boolean = P(\"$a\") == P(\"1\")", 2, "false")]
  [TestCase("enum class E { A, B }\ndata class P(val e: E)\nfun f(a: Int): Boolean = P(E.entries[a]) == P(E.B)", 1, "true")]
  [TestCase("data class Q(val n: Int)\ndata class P(val q: Q)\nfun f(a: Int): Boolean = P(Q(a)) == P(Q(1))", 1, "true")]
  [TestCase("class H(val n: Int)\ndata class P(val h: H)\nfun f(a: Int): Boolean = P(H(a)) == P(H(a))", 1, "false")]
  [TestCase("data class P(val a: IntArray)\nfun f(a: Int): Boolean { val x = intArrayOf(a); return P(x) == P(x) && P(x) != P(intArrayOf(a)) }", 1, "true")]
  [TestCase("data class P(val x: Long) { fun twice(): P = P(x * 2) }\nfun f(a: Int): Long = P(a.toLong()).twice().copy().x", 3, "6")]
  public void DataClasses_HaveKotlinsMeaning(string source, object a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("enum class E { A { } }", "PLY1640")]
  [TestCase("enum class E { }", "PLY1640")]
  [TestCase("enum class E(var k: Int) { A(1) }", "PLY1640")]
  [TestCase("enum class E { A; val k = 1 }", "PLY1640")]
  [TestCase("enum class E(val k: Int) { A(1); val twice: Int get() = k * 2 }", "PLY1640")]
  [TestCase("enum class E(val k: Int) { A(1, 2) }", "PLY1630")]
  [TestCase("enum class E(val k: Int) { A(j = 1) }", "PLY1630")]
  [TestCase("enum class E(val k: Int) { A }", "PLY1630")]
  [TestCase("fun g(): Int = 1\nenum class E(val k: Int) { A(g()) }", "PLY1630")]
  [TestCase("enum class E { A }\nfun f(): Int = E.A.k", "PLY1630")]
  [TestCase("enum class E { A }\nfun f(): Int = E.values(1).size", "PLY1630")]
  [TestCase("enum class E { A }\nfun f(): Int = E.valueOf().ordinal", "PLY1630")]
  [TestCase("data class P()", "PLY1640")]
  [TestCase("data class P(val x: Int, y: Int)", "PLY1640")]
  [TestCase("data class P(val x: Int)\nfun f(): Int = P(1).component2()", "PLY1630")]
  [TestCase("data class P(val x: Int)\nfun f(): Int = P(1).copy(y = 2).x", "PLY1630")]
  [TestCase("class C(val x: Int)\nfun f(): Int { val (a) = C(1); return a }", "PLY1630")]
  [TestCase("fun f(): Int { val (a, b) = 1; return a }", "PLY1640")]
  public void UseOutsideTheSubset_IsRefusedWithTheCodeOfItsFamily(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
      Assert.That(result.Diagnostics[0].Line, Is.GreaterThan(0));
    });
  }

}
