using System;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The statements a branch of an <c>if</c> or <c>when</c> value needs run only when the branch is taken
/// (#2924), as MediaDroyd's <c>TgaDecoder.readPixel</c> reads its bytes. The outcomes are those of
/// <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinBranchStatementsTests {

  private const string Source = "class In(private val d: IntArray) {\n  private var pos = 0\n  fun u8(): Int = d[pos++]\n  fun at(): Int = pos\n}\nfun f(a: Int): String {\n  val i = In(intArrayOf(1, 2, 3, 4, 5, 6, 7, 8))\n  val x = if (a > 1) i.u8() else i.u8().let { v -> v * 10 + i.u8() }\n  val y = when {\n    a == 0 -> i.u8()\n    i.u8() > 3 -> 7\n    else -> i.u8().let { it + 100 }\n  }\n  val z = when (a) {\n    in 0..1 -> i.u8().let { it * 2 }\n    else -> -1\n  }\n  return \"$x $y $z ${i.at()}\"\n}";

  // Each branch of the if, of a when without subject - its second condition reading - and of a when with one.
  [TestCase(0, "12 3 8 4")]
  [TestCase(1, "12 104 10 5")]
  [TestCase(2, "1 103 -1 3")]
  [TestCase(5, "1 103 -1 3")]
  public void ABranch_RunsOnlyWhenTaken(int a, string expected) {
    var result = KotlinFrontend.Import("Snippet.kt", Source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a])), Is.EqualTo(expected));
  }

}
