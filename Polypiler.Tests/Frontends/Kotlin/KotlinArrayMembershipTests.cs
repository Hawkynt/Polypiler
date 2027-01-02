using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary><c>x in array</c> and <c>x !in array</c> (#4994). The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinArrayMembershipTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("in: an array", "fun f(a: Int): String { val t = intArrayOf(5, 6); return \"${a + 4 in t} ${a + 4 !in t} ${a in arrayOf(1, 7)}\" }", [(1, "true false true"), (2, "true false false"), (3, "false true false")]),
    ("in: strings and characters", "fun f(a: Int): String = \"${\"p$a\" in arrayOf(\"p1\", \"p2\")} ${'a' + a in charArrayOf('b', 'x')}\"", [(1, "true true"), (2, "true false"), (3, "false false")]),
    ("in: a when", "val t = longArrayOf(1L, 2L)\nfun f(a: Int): String = when (a.toLong()) { in t -> \"in\"; !in longArrayOf(9L) -> \"out\"; else -> \"nine\" }", [(1, "in"), (3, "out"), (9, "nine")]),
    ("in: the array before the value", "var l = \"\"\nfun t(): IntArray { l += \"t\"; return intArrayOf(1, 2) }\nfun v(a: Int): Int { l += \"v\"; return a }\nfun f(a: Int): String { l = \"\"; val b = v(a) in t(); return \"$b $l\" }", [(1, "true tv"), (3, "false tv")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void AnElementInAnArray_IsFoundAsKotlinFindsIt(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  [TestCase("fun f(a: Int): Boolean = 0.5 in doubleArrayOf(0.5)", "an in test of anything but")]
  public void AFloatingPointArray_IsRefusedByName(string source, string message)
    => Assert.That(() => KotlinOutcomes.Import(source), Throws.InvalidOperationException.With.Message.Contains(message));
}
