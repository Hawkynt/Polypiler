using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>Jumps out of two and more inlined lambdas (#4547): the flag they go by outlives the lowering that finds a type, and C# sees the value they leave as assigned. The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinNestedJumpsTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("continue out of two", "fun f(a: Int): String { var t = 0\n  for (i in 1..3) t += listOf(1, 2).sumOf { x -> listOf(x).sumOf { if (it == 2 && i == a) continue; it } }\n  return \"$t\" }", [(2, "6"), (9, "9")]),
    ("return@map out of two", "fun f(a: Int): String = listOf(1, 2).map { x -> listOf(3, 4).sumOf { b -> if (b == 4 && x == a) return@map -1; b } }.toString()", [(1, "[-1, 7]"), (9, "[7, 7]")]),
    ("break out of two", "fun f(a: Int): String { var t = 0\n  for (i in 1..3) { t += 100; t += listOf(1, 2).sumOf { x -> listOf(x).sumOf { if (it == 2 && i == a) break; it } } }\n  return \"$t\" }", [(2, "203"), (9, "309")]),
    ("continue@label out of two", "fun f(a: Int): String { var t = 0\n  o@ for (i in 1..3) for (j in 1..2) { t += 1; t += listOf(1, 2).sumOf { x -> listOf(x).sumOf { if (it == 2 && i == a) continue@o; it } } }\n  return \"$t\" }", [(2, "17"), (9, "24")]),
    ("break@label out of two", "fun f(a: Int): String { var t = 0\n  o@ for (i in 1..3) for (j in 1..2) { t += 1; t += listOf(1, 2).sumOf { x -> listOf(x).sumOf { if (it == 2 && i == a) break@o; it } } }\n  return \"$t\" }", [(2, "9"), (9, "24")]),
    ("continue out of one", "fun f(a: Int): String { var t = 0\n  for (i in 1..3) t += listOf(1, 2).sumOf { if (it == 2 && i == a) continue; it }\n  return \"$t\" }", [(2, "6"), (9, "9")]),
    ("out of three", "fun f(a: Int): String { var t = 0\n  for (i in 1..3) t += listOf(1, 2).sumOf { x -> listOf(x).sumOf { y -> listOf(y, 5).sumOf { if (it == 2 && i == a) continue; it } } }\n  return \"$t\" }", [(2, "26"), (9, "39")]),
    ("forEach in forEach", "fun f(a: Int): String { var s = \"\"\n  for (i in 1..3) { listOf(1, 2).forEach { x -> listOf(x, 7).forEach { if (it == 2 && i == a) continue; s += it } }; s += \";\" }\n  return s }", [(2, "1727;171727;"), (9, "1727;1727;1727;")]),
    ("return@forEach of the outer", "fun f(a: Int): String { var s = \"\"\n  listOf(1, 2, 3).forEach { x -> listOf(4, 5).forEach { y -> if (y == 5 && x == a) return@forEach; s += \"$x$y \" }; s += \";\" }\n  return s }", [(1, "14 ;24 25 ;34 35 ;"), (9, "14 15 ;24 25 ;34 35 ;")]),
    ("a label on the outer", "fun f(a: Int): String { var s = \"\"\n  listOf(1, 2, 3).forEach o@{ x -> listOf(4, 5).forEach { y -> if (y == 5 && x == a) return@o; s += \"$x$y \" }; s += \";\" }\n  return s }", [(1, "14 24 25 ;34 35 ;"), (9, "14 15 ;24 25 ;34 35 ;")]),
    ("return of the function out of two", "fun f(a: Int): String { val t = listOf(1, 2).sumOf { x -> listOf(x).sumOf { if (it == a) return \"r$it\"; it } }\n  return \"$t\" }", [(2, "r2"), (9, "3")]),
    ("return@filter out of any", "fun f(a: Int): String = listOf(1, 2, 3).filter { x -> listOf(1, 2).any { y -> if (x == a) return@filter true; x == y } }.toString()", [(3, "[1, 2, 3]"), (9, "[1, 2]")]),
    ("return@let out of map", "fun f(a: Int): String = a.let { z -> listOf(1, 2).map { y -> if (y == z) return@let \"L$y\"; y }.toString() }", [(2, "L2"), (9, "[1, 2]")]),
    ("in a while", "fun f(a: Int): String { var i = 0; var t = 0\n  while (i < 4) { i += 1; t += listOf(1, 2).sumOf { x -> listOf(x).sumOf { if (it == 2 && i == a) continue; it } } }\n  return \"$t\" }", [(2, "9"), (9, "12")]),
    ("two in one loop", "fun f(a: Int): String { var t = 0\n  for (i in 1..4) { t += listOf(1, 2).sumOf { x -> listOf(x).sumOf { if (it == 2 && i == a) continue; if (i == a + 1) break; it } } }\n  return \"$t\" }", [(2, "3"), (9, "12")]),
    ("a loop inside the lambda", "fun f(a: Int): String = listOf(1, 2).map { x -> var t = 0; for (k in 1..3) { if (k == x + a) return@map -t; t += k }; t }.toString()", [(1, "[-1, -3]"), (9, "[6, 6]")]),
    ("a loop in the lambda, a lambda in it", "fun f(a: Int): String { var t = 0\n  for (i in 1..2) t += listOf(1, 2).sumOf { x -> var u = 0; for (k in 1..3) u += listOf(k).sumOf { if (it == x + a) continue; it }; u }\n  return \"$t\" }", [(1, "14"), (9, "24")]),
    ("a try between", "fun f(a: Int): String { var s = \"\"\n  for (i in 1..3) { listOf(1, 2).forEach { x -> try { listOf(x).forEach { if (it == 2 && i == a) continue; s += it } } finally { s += \"f\" } }; s += \";\" }\n  return s }", [(2, "1f2f;1ff1f2f;"), (9, "1f2f;1f2f;1f2f;")]),
    ("a double", "fun f(a: Int): String = listOf(1, 2).map { x -> listOf(3, 4).sumOf { b -> if (b == 4 && x == a) return@map 1.5; b * 1.0 } }.toString()", [(1, "[1.5, 7.0]"), (9, "[7.0, 7.0]")]),
    ("a boolean", "fun f(a: Int): String = listOf(1, 2).map { x -> listOf(3, 4).any { b -> if (b == 4 && x == a) return@map false; b == x + 2 } }.toString()", [(1, "[true, true]"), (9, "[true, true]")]),
    ("a nullable", "fun f(a: Int): String { val r: String? = a.let { z -> listOf(1, 2).forEach { if (it == z) return@let null }; \"n$z\" }; return \"$r\" }", [(2, "null"), (9, "n9")]),
    ("a list", "fun f(a: Int): String = a.let { z -> listOf(1, 2).forEach { if (it == z) return@let listOf(0) }; listOf(z) }.toString()", [(2, "[0]"), (9, "[9]")]),
    ("an object", "class Ob70(val q: Int)\nfun f(a: Int): String = \"${a.let { z -> listOf(1, 2).forEach { if (it == z) return@let Ob70(0) }; Ob70(z) }.q}\"", [(2, "0"), (9, "9")]),
    ("an enum entry", "enum class En71 { A, B }\nfun f(a: Int): String = \"${a.let { z -> listOf(1, 2).forEach { if (it == z) return@let En71.A }; En71.B }}\"", [(2, "A"), (9, "B")]),
    ("an array", "fun f(a: Int): String = \"${a.let { z -> listOf(1, 2).forEach { if (it == z) return@let intArrayOf(7) }; intArrayOf(z) }[0]}\"", [(2, "7"), (9, "9")]),
    ("a char", "fun f(a: Int): String = \"${a.let { z -> listOf(1, 2).forEach { if (it == z) return@let 'x' }; 'y' }}\"", [(2, "x"), (9, "y")]),
    ("a map", "fun f(a: Int): String = a.let { z -> listOf(1, 2).forEach { if (it == z) return@let mapOf(1 to 2) }; mapOf(z to 3) }.toString()", [(2, "{1=2}"), (9, "{9=3}")]),
    ("a function value", "fun f(a: Int): String { val g: (Int) -> Int = a.let { z -> listOf(1, 2).forEach { if (it == z) return@let { q: Int -> q + 1 } }; { q: Int -> q * z } }; return \"${g(5)}\" }", [(2, "6"), (9, "45")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void TheJump_LeavesEveryLambda(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  // What no flag leaves has the declaration it had.
  [TestCase("fun f(a: Int): String = listOf(1, 2).map { if (it == a) return@map -1; it }.toString()")]
  [TestCase("fun f(a: Int): String = listOf(1, 2).map { x -> listOf(3, 4).sumOf { b -> b + x } }.toString()")]
  public void AReturnOutOfOneLambda_GivesTheValueNoPlaceholder(string source)
    => Assert.That(KotlinOutcomes.CSharp(source), Does.Contain("int value;").And.Not.Contain("int value = 0;"));

}
