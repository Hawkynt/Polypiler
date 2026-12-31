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
/// iteration. The expected values are those kotlinc 2.4.21 prints on openjdk 21 and 27.
/// </summary>
[TestFixture]
public sealed class KotlinReversedTests {

  private const string Source = "data class P(val x: Int)\nfun f(a: Int): String {\n"
    + "  val longs = generateSequence(a.toLong() * 70000) { it ushr 8 }.takeWhile { it > 0 }.toList().reversed()\n"
    + "  val empty = listOf<String>().reversed()\n  val one = listOf(\"z\").reversed()\n"
    + "  val m = mutableListOf(P(1), P(2), P(3))\n  val r = m.reversed()\n  m.add(P(4))\n"
    + "  val s = mutableSetOf(3, 1, 2).reversed()\n  val bytes = longs.map { it.toByte() }\n"
    + "  return \"$longs ${empty.size} $one $r ${m.size} $s $bytes\"\n}\n";

  private const string Five = "[5, 1367, 350000] 0 [z] [P(x=3), P(x=2), P(x=1)] 4 [2, 1, 3] [5, 87, 48]";
  private const string Zero = "[] 0 [z] [P(x=3), P(x=2), P(x=1)] 4 [2, 1, 3] []";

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

  // A set changed afterwards, in the order of insertion and in the JVM's; one passed and one that may be null; twice; a list of
  // lists; doubles by their bits; an own extension first; the operands before it; a set beside a LinkedHashSet that is no receiver.
  [TestCase("fun f(a: Int): String {\n  val s = mutableSetOf(3, 1, a)\n  val r = s.reversed()\n  s.add(9)\n  s.remove(3)\n  return \"$r $s\"\n}", 2, "[2, 1, 3] [1, 2, 9]")]
  [TestCase("fun f(a: Int): String = hashSetOf(3, 1, a, 17).reversed().toString()", 2, "[3, 2, 17, 1]")]
  [TestCase("fun g(s: Set<Long>) = s.reversed()\nfun f(a: Int): String = g(setOf(5L, 4L, a.toLong())).toString()", 6, "[6, 4, 5]")]
  [TestCase("fun g(l: List<Int>?): List<Int>? = l?.reversed()\nfun f(a: Int): String = \"${g(null)} ${g(listOf(1, a))}\"", 2, "null [2, 1]")]
  [TestCase("fun f(a: Int): String = listOf(1, a, 3).reversed().reversed().toString()", 2, "[1, 2, 3]")]
  [TestCase("fun f(a: Int): String = listOf(listOf(1, a), listOf(3)).reversed().map { it.reversed() }.toString()", 2, "[[3], [2, 1]]")]
  [TestCase("fun f(a: Int): String = listOf(0.0, -0.0, Double.NaN, a + 0.5).reversed().toString()", 1, "[1.5, NaN, -0.0, 0.0]")]
  [TestCase("fun List<Int>.reversed(): String = \"own $size\"\nfun f(a: Int): String = listOf(1, a).reversed()", 2, "own 2")]
  [TestCase("var log = \"\"\nfun l(): List<Int> { log += \"l\"; return listOf(1, 2) }\nfun b(): Int { log += \"b\"; return 1 }\nfun f(a: Int): String { val t = a + l().reversed()[0] + b(); return \"$t $log\" }", 1, "4 lb")]
  [TestCase("fun f(a: Int): String {\n  val s = linkedSetOf(3, 1, a)\n  val r = s.toList().reversed()\n  s.add(9)\n  return \"$r ${setOf(1, a).reversed()} ${listOf(1, 1, a).toSet().reversed()}\"\n}", 2, "[2, 1, 3] [2, 1] [2, 1]")]
  public void Reversed_HasKotlinsMeaning(string source, int a, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a])), Is.EqualTo(expected));

  // The JDK's own reversed() of a LinkedHashSet, a member since JDK 21, is a view: what is added to the set later shows in it.
  [TestCase("fun f(): String = linkedSetOf(3, 1, 2).reversed().toString()")]
  [TestCase("fun f(): String {\n  val s = linkedSetOf(3, 1)\n  val r = s.reversed()\n  s.add(9)\n  return r.toString()\n}")]
  [TestCase("fun g(s: LinkedHashSet<Int>) = s.reversed()\nfun f(): String = g(LinkedHashSet<Int>()).toString()")]
  [TestCase("typealias S = LinkedHashSet<Int>\nfun g(s: S) = s.reversed().toString()")]
  [TestCase("fun mk() = linkedSetOf(1, 2)\nclass H { val s = mk() }\nfun f(h: H): String = h.s.reversed().toString()")]
  [TestCase("fun f(): String = \"${linkedSetOf(3, 1).reversed()}\"")]
  public void AViewOfALinkedHashSet_IsRefusedByName(string source)
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics), Does.Contain("PLY1620").And.Contain("s.toList().reversed()"));

  [Test]
  public void ALinkedHashSetOfAnotherFile_IsRefusedByName() {
    var result = KotlinFrontend.Import([new KotlinSource("A.kt", "fun mk() = linkedSetOf(1, 2)"), new KotlinSource("B.kt", "fun f(): String = mk().reversed().toString()")]);
    Assert.That(string.Join("\n", result.Diagnostics), Does.Contain("s.toList().reversed()"));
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
