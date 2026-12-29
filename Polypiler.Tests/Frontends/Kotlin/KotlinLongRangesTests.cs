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
/// <c>LongRange</c> and <c>LongProgression</c> as values (#4328), as <c>IntRange</c> is (#2552): made of <c>Long</c> ends,
/// read, looped, compared and tested with <c>in</c> without a difference that overflows; a <c>Long</c> in an <c>IntRange</c>; <c>IntRange.EMPTY</c> and <c>LongRange.EMPTY</c>.
/// The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinLongRangesTests {

  private const string Ranges = "fun span(a: Long, n: Long): LongRange = a until a + n\nfun pick(r: LongRange?): Long? = if (r == null) null else r.last\n\nfun f(): String {\n    val lines = mutableListOf<String>()\n    val r = 3L..7L\n    val reads = mutableListOf<LongRange>()\n    reads.add(span(10L, 4L))\n    reads.add(span(5L, 0L))\n    val big = 4000000000L..4000000004L\n    val s = StringBuilder()\n    for (x in 10L downTo 1L step 3) s.append(x).append(',')\n    val inside = 12 until 20\n    lines.add(\"${r.first} ${r.last} ${r.count()} ${5L in r} ${8L in r} ${r.isEmpty()} ${reads[1].isEmpty()} ${reads.map { it.count() }}\")\n    lines.add(\"${big.first} ${big.count()} ${4000000002L in big} ${big.reversed().toList()} $s ${(0L..10L step 4).toList()}\")\n    lines.add(\"${pick(r)} ${pick(null)} ${reads.none { it.first in inside && it.last in inside && it.count() > 64 }} ${13L in inside} ${20L in inside}\")\n    lines.add(\"${r == 3L..7L} ${(5L..1L) == (9L..2L)} ${(0..Long.MAX_VALUE step Long.MAX_VALUE).toList()} ${(Long.MIN_VALUE until Long.MIN_VALUE).isEmpty()}\")\n    lines.add(\"${(1L..9L step 2).count()} ${7L in (1L..9L step 2)} ${6L in (1L..9L step 2)} ${(0..4L).last} ${(2..5L).first}\")\n    val none: IntRange = IntRange.EMPTY\n    lines.add(\"${none.isEmpty()} ${none.first} ${none.last} ${3 in none} ${LongRange.EMPTY.count()} ${none == (5..1)} ${LongRange.EMPTY.first}\")\n    return lines.joinToString(\"|\")\n}\n";

  private const string Expected = "3 7 5 true false false true [4, 0]|4000000000 5 true [4000000004, 4000000003, 4000000002, 4000000001, 4000000000] 10,7,4,1, [0, 4, 8]|7 null true true false|true true [0, 9223372036854775807] true|5 true false 4 2|true 1 0 false 0 true 1";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // Read, empty, beyond Int, downTo with a step in a loop, the ends of Long, the types, a Long in an IntRange, equality, mixed ends, IntRange.EMPTY and LongRange.EMPTY.
  [Test]
  public void LongRanges_AreKotlins()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Ranges), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  // An Int in a LongRange is widened; contains(x) is x in p; ends the whole range of Long apart count without overflow.
  [TestCase("fun f(a: Long): Boolean = 3 in (0L..a)", "true")]
  [TestCase("fun f(a: Long): Boolean = (0L..a).contains(9L)", "false")]
  [TestCase("fun f(a: Long): Boolean = (0..a.toInt()).contains(1L)", "true")]
  [TestCase("fun f(a: Long): Boolean = (0L..a step 2).contains(4L)", "true")]
  [TestCase("fun f(a: Long): Int = (a downTo Long.MIN_VALUE step Long.MAX_VALUE).count()", "2")]
  public void TheEdgesOfLongRanges_AreKotlins(string source, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [5L])), Is.EqualTo(expected));

  [TestCase("fun f(a: Long): Long = (0L..a step 0L).last", "trap: argument out of range")]
  [TestCase("fun f(a: Long): Long = (0L..a step -2L).last", "trap: argument out of range")]
  public void AStepThatIsNotPositive_Throws(string source, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [5L])), Is.EqualTo(expected));

  [TestCase("fun f(a: Long): String = \"${0L..a}\"", "PLY1620")]
  [TestCase("fun f(a: ULong): ULong = (0uL..a).last", "PLY1640")]
  [TestCase("fun f(a: Long): Boolean = 'c' in (0L..a step 2)", "PLY1640")]
  public void OutsideTheSubset_IsRefused(string source, string code)
    => Assert.That(KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code));

  // Kotlin compares ranges by their ends, the IR's search and its sets and maps compare objects by identity: a list is
  // searched element by element, a set or a map of ranges is refused.
  private const string Searched = "fun f(a: Int): String = \"\" + (1..a in listOf(1..2, 3..4)) + \" \" + listOf(0..1, 1..a).indexOf(1..2) + \" \" + (1L..a.toLong() in listOf(1L..2L))";

  [TestCase(2, "true 1 true")]
  [TestCase(3, "false -1 false")]
  public void AListOfRanges_IsSearchedByTheirEnds(int a, string expected) {
    var module = Import(Searched);
    Assert.Multiple(() => {
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a])), Is.EqualTo(expected));
      var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
      Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [a]), Is.EqualTo(expected), text);
    });
  }

  [TestCase("fun f(a: Int): Int = setOf(1..a, 1..2).size")]
  [TestCase("fun f(a: Int): Int? = mapOf(1..a to 5)[1..2]")]
  [TestCase("fun f(a: Long): Int = setOf(1L..a).size")]
  public void KeysOfRanges_AreRefused(string source)
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics), Does.Contain("PLY1640").And.Contain("compares by equals and hashCode"));

  [Test]
  public void InCSharp_LongRangesAreKotlins() {
    var text = LegalizedCSharp.Emit(Import(Ranges), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }
}
