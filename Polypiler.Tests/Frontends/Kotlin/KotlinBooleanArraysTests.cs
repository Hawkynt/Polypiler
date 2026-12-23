using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>BooleanArray</c> in the Kotlin frontend (#2700): an array of the IR's truth values. What a snippet
/// computes in the interpreter, with <c>kotlinc</c>'s results, and what is refused. The fixture
/// <c>Booleans.kt</c> holds the behavior against <c>kotlinc</c> and the C# backend.
/// </summary>
[TestFixture]
public sealed class KotlinBooleanArraysTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  // Made empty, from values and by an initializer; read, written, counted; a parameter, a property,
  // an array of them; the bounds of an empty one and just inside and outside the last index.
  [TestCase("fun f(a: Int): String {\n  val m = BooleanArray(a)\n  if (a > 1) m[1] = true\n  return \"\" + m.size + m.count { it }\n}", 3, "31")]
  [TestCase("fun f(a: Int): String {\n  val m = BooleanArray(a)\n  if (a > 1) m[1] = true\n  return \"\" + m.size + m.count { it }\n}", 0, "00")]
  [TestCase("fun f(a: Int): String {\n  val m = booleanArrayOf(a > 0, true)\n  return \"\" + m[0] + m[1]\n}", -1, "falsetrue")]
  [TestCase("fun f(a: Int): Int = BooleanArray(4) { it < a }.count { it }", 2, "2")]
  [TestCase("fun g(m: BooleanArray): Boolean = m[m.size - 1]\nfun f(a: Int): Boolean = g(BooleanArray(a + 1) { it == a })", 3, "true")]
  [TestCase("class P(n: Int) {\n  val on = BooleanArray(n)\n}\nfun f(a: Int): Int {\n  val p = P(3)\n  p.on[a] = !p.on[a]\n  return p.on.count { it }\n}", 2, "1")]
  [TestCase("fun f(a: Int): Int {\n  val g = Array(2) { BooleanArray(2) }\n  g[a][a] = true\n  var n = 0\n  for (r in g) for (c in r) if (c) n++\n  return n\n}", 1, "1")]
  public void ABooleanArray_IsAnArrayOfTruthValues(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase(2, "trap: index out of range")]
  [TestCase(-1, "trap: index out of range")]
  public void AnIndexOutside_Traps(int a, string trap)
    => Assert.That(Run("fun f(a: Int): Boolean = BooleanArray(2)[a]", a), Does.Contain(trap));

  [TestCase("fun f(a: UBooleanArray) {}", "PLY1640")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
