using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>reversed()</c> of a list or a set (#4370): a new list of the elements in the reverse order of
/// iteration. The expected values are those kotlinc 2.4.21 prints.
/// </summary>
[TestFixture]
public sealed class KotlinReversedTests {

  private const string Source = "data class P(val x: Int)\nfun f(a: Int): String {\n"
    + "  val longs = generateSequence(a.toLong() * 70000) { it ushr 8 }.takeWhile { it > 0 }.toList().reversed()\n"
    + "  val empty = listOf<String>().reversed()\n  val one = listOf(\"z\").reversed()\n"
    + "  val m = mutableListOf(P(1), P(2), P(3))\n  val r = m.reversed()\n  m.add(P(4))\n"
    + "  val s = linkedSetOf(3, 1, 2).reversed()\n  val bytes = longs.map { it.toByte() }.toByteArray()\n"
    + "  return \"$longs ${empty.size} $one $r ${m.size} $s ${bytes.joinToString()}\"\n}\n";

  private const string Five = "[5, 1367, 350000] 0 [z] [P(x=3), P(x=2), P(x=1)] 4 [2, 1, 3] 5, 87, 48";
  private const string Zero = "[] 0 [z] [P(x=3), P(x=2), P(x=1)] 4 [2, 1, 3] ";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [TestCase(5, Five)]
  [TestCase(0, Zero)]
  public void Reversed_IsANewListInTheReverseOrder(int a, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Source), new PrototypeCall("f", [a])), Is.EqualTo(expected));

  [Test]
  public void Reversed_RunsInCSharp() {
    var text = LegalizedCSharp.Emit(Import(Source), CSharpProfile.Default)[0].Content;
    var compiled = GeneratedCSharp.Compile(text, false);
    Assert.Multiple(() => {
      Assert.That(compiled.Method("f").Invoke(null, [5]), Is.EqualTo(Five), text);
      Assert.That(compiled.Method("f").Invoke(null, [0]), Is.EqualTo(Zero), text);
    });
  }

  [TestCase("fun f(): List<Int> = listOf(1).reversed(1)")]
  [TestCase("fun f(): Int = mapOf(1 to 2).reversed().size")]
  public void OtherForms_AreRefused(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member("PLY1620"), string.Join("\n", result.Diagnostics));
    });
  }
}
