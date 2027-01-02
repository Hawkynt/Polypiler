using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>Infix calls of functions the program declares for a receiver or in a class (#4853), also of a name of the library, <c>until</c> and <c>to</c>. The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinInfixCallsTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("infix: until", "infix fun Int.until(o: Int): Int = 78\nfun f(a: Int): String = \"${a until 3} ${(1L until 3L).last}\"", [(1, "78 2")]),
    ("infix: until of a loop", "infix fun Int.until(o: Int): List<Int> = listOf(this, o, 9)\nfun f(a: Int): String { var s = \"\"; for (i in a until 3) s += i; for (i in 1L until 3L) s += \"L$i\"; return \"$s ${9 in (a until 3)} ${9 in a until 3}\" }", [(1, "139L1L2 true true")]),
    ("infix: downTo and step of a loop", "infix fun Int.downTo(o: Int): IntRange = o..this\ninfix fun IntProgression.step(o: Int): IntProgression = first..o\nfun f(a: Int): String { var s = \"\"; for (i in 4 downTo a) s += i; for (i in 1..9 step 3) s += \"s$i\"; return s }", [(1, "1234s1s2s3")]),
    ("infix: to", "infix fun Int.to(o: Int): Int = this * 10 + o\nfun f(a: Int): String = \"${a to 3} ${\"x\" to 3} ${mapOf(\"k\" to 1)}\"", [(1, "13 (x, 3) {k=1}")]),
    ("infix: to in mapOf", "infix fun String.to(o: Int): Pair<String, Int> = Pair(this + \"!\", o + 1)\nfun f(a: Int): String = \"${mapOf(\"k\" to a)} ${mapOf(\"k\" to \"v\")}\"", [(1, "{k!=2} {k=v}")]),
    ("infix: to in mutableMapOf", "infix fun String.to(o: Int): Pair<String, Int> = Pair(this + \"!\", o + 1)\nfun f(a: Int): String = \"${mutableMapOf(\"k\" to a, \"j\" to 2)} ${hashMapOf(\"k\" to a)[\"k!\"]}\"", [(1, "{k!=2, j!=3} 2")]),
    ("infix: a name of the program", "infix fun Int.plusTwice(o: Int): Int = this + 2 * o\ninfix fun String.glue(o: String): String = this + \"-\" + o\ninfix fun String.glue(o: Int): String = this + \"+\" + o\nfun f(a: Int): String = \"${a plusTwice 3} ${\"x\" glue a glue \"y\"}\"", [(1, "7 x+1-y")]),
    ("infix: a member", "class P(val n: Int) { infix fun join(o: P): P = P(n * 10 + o.n); infix fun and(k: Int): Int = n and k; infix fun to(k: Int): String = \"$n>$k\" }\nfun f(a: Int): String = \"${(P(a) join P(2) join P(3)).n} ${P(a) and 3} ${P(a) to 4}\"", [(1, "123 1 1>4")]),
    ("infix: a member of an interface", "interface I { infix fun or(o: I): String }\nclass C(val n: String) : I { override fun or(o: I): String = \"($n|${(o as C).n})\" }\nfun f(a: Int): String { val x: I = C(\"a$a\"); return x or C(\"b\") }", [(1, "(a1|b)")]),
    ("infix: bits of other types", "infix fun Byte.and(o: Int): Int = toInt() and o\ninfix fun Byte.shl(n: Int): Int = toInt() shl n\ninfix fun Int.and(o: Long): Long = toLong() and o\nfun f(a: Int): String = \"${a.toByte() and 3} ${a.toByte() shl 4} ${7 and 2L} ${7 and a}\"", [(1, "1 16 2 1")]),
    ("infix: coerceAtLeast by name", "infix fun Int.coerceAtLeast(o: Int): Int = 4\nfun f(a: Int): String = \"${a coerceAtLeast 9} ${a.coerceAtLeast(9)}\"", [(1, "4 4")]),
    ("infix: a library function in infix form", "infix fun Set<Int>.union(o: Set<Int>): Int = 3\nfun f(a: Int): String = \"${setOf(a) union setOf(2)}\"", [(1, "3")]),
    ("infix: in a class", "class C { infix fun Int.until(o: Int): Int = 5; fun go() = 1 until 2 }\nfun f(a: Int): String = \"${C().go()} ${(a until 2).last}\"", [(1, "5 1")]),
    ("infix: an enum", "enum class E { A, B; infix fun with(o: E): String = name + o.name }\ninfix fun E.then(o: E): String = o.name + name\nfun f(a: Int): String = \"${E.A with E.B} ${E.A then E.B}\"", [(1, "AB BA")]),
    ("infix: order of evaluation", "var s = \"\"\nfun p(x: Int): Int { s += x; return x }\ninfix fun Int.mix(o: Int): Int { s += \"m\"; return this * o }\nfun f(a: Int): String { s = \"\"; val r = p(2) mix p(3) mix p(4); return \"$r $s\" }", [(1, "24 23m4m")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void TheInfixCall_CallsWhatKotlincCalls(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

}
