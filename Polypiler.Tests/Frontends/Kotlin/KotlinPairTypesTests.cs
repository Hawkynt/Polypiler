using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>A pair of variables a test proved not null holds their values (#4999), and a <c>when</c> whose last branch throws has the type of the others (#5000). The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinPairTypesTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("smart: the pairs of a parser", "fun d(t: String): Map<Int, Double> = t.split(';').mapNotNull { part ->\n  val h = part.substringBefore('=', \"\").toIntOrNull()\n  val m = part.substringAfter('=', \"\").toDoubleOrNull()\n  if (h != null && m != null) h to m else null\n}.toMap()\nfun f(a: Int): String = \"${d(\"$a=5.5;x=1;7=2.0;8=\")}\"", [(1, "{1=5.5, 7=2.0}"), (2, "{2=5.5, 7=2.0}")]),
    ("smart: after a return", "fun n(a: Int): Int? = if (a > 1) a else null\nfun f(a: Int): String { val x = n(a) ?: return \"none\"; val y = n(a + 1); if (y == null) return \"no\"; val p = x to y; return \"${p.first + p.second}\" }", [(1, "none"), (2, "5")]),
    ("smart: Pair and Triple", "fun n(a: Int): Int? = if (a > 1) a else null\nfun f(a: Int): String { val x = n(a); if (x == null) return \"-\"; val p = Pair(x, \"s\"); val t = Triple(x, p, x); return \"${p.first + 1} ${t.third * 2} $t\" }", [(1, "-"), (2, "3 4 (2, (2, s), 2)")]),
    ("smart: not proved stays null", "fun n(a: Int): Int? = if (a > 1) a else null\nfun f(a: Int): String { val x = n(a); val p = x to 1; return \"$p ${p.first ?: -1}\" }", [(1, "(null, 1) -1"), (2, "(2, 1) 2")]),
    ("smart: a var assigned null later", "fun n(a: Int): Int? = if (a > 1) a else null\nfun f(a: Int): String { var x = n(a); if (x == null) return \"-\"; val p = x to 1; x = null; return \"${p.first + 1} $x\" }", [(1, "-"), (2, "3 null")]),
    ("smart: the declared type keeps its null", "fun n(a: Int): Int? = if (a > 1) a else null\nfun f(a: Int): String { val x = n(a); if (x == null) return \"-\"; val p: Pair<Int?, Int> = x to 1; return \"${p.first ?: 0} $p\" }", [(1, "-"), (2, "2 (2, 1)")]),
    ("smart: a string", "fun n(a: Int): Int? = if (a > 1) a else null\nfun g(a: Int): String? = if (a > 1) \"q$a\" else null\nfun f(a: Int): String { val s = g(a); return if (s != null) (s to s.length).first.length.toString() else \"-\" }", [(1, "-"), (2, "2")]),
    ("branches: a when that may throw", "enum class M { A, B, C }\nfun g(m: M, x: Int): Int { val (o, k) = when (m) { M.A -> \"a\" to x; M.B -> \"bb\" to 1 - x; M.C -> error(\"unreachable\") }; return o.length * 10 + k }\nfun f(a: Int): String = try { \"${g(M.entries[a], 5)}\" } catch (e: IllegalStateException) { \"E \" + e.message }", [(0, "15"), (1, "16"), (2, "E unreachable")]),
    ("branches: the throw first", "enum class M { A, B, C }\nfun g(m: M, x: Int): Int { val (o, k) = when (m) { M.A -> throw IllegalStateException(\"t\"); M.B -> \"bb\" to 1 - x; M.C -> \"c\" to x }; return o.length * 10 + k }\nfun f(a: Int): String = try { \"${g(M.entries[a], 5)}\" } catch (e: IllegalStateException) { \"E \" + e.message }", [(0, "E t"), (1, "16"), (2, "15")]),
    ("branches: an if", "fun f(a: Int): String { val (x, y) = if (a > 1) a to \"p\" else error(\"low\"); return \"$x$y\" }", [(2, "2p")]),
    ("branches: a try", "fun f(a: Int): String { val (x, y) = try { \"${a}x\".toInt() to 1 } catch (e: NumberFormatException) { a to 7 }; return \"$x$y\" }", [(1, "17"), (2, "27")]),
    ("branches: lists", "fun f(a: Int): String { val (x, y) = when (a) { 1 -> listOf(1, 2); 2 -> listOf(3, 4, 5); else -> error(\"n\") }; return \"$x$y\" }", [(1, "12"), (2, "34")]),
    ("branches: a data class", "data class P(val l: Int, val r: String)\nfun f(a: Int): String { val (x, y) = if (a > 1) P(a, \"p\") else P(0, \"z\"); return \"$x$y\" }", [(1, "0z"), (2, "2p")]),
    ("branches: a return in one", "fun f(a: Int): String { val (x, y) = when (a) { 1 -> return \"out\"; else -> a to \"q\" }; return \"$x$y\" }", [(1, "out"), (2, "2q")]),
    ("branches: a receiver", "fun f(a: Int): String { val n = (when (a) { 1 -> \"one\"; 2 -> \"three\"; else -> error(\"n\") }).length; return \"$n\" }", [(1, "3"), (2, "5")]),
    ("branches: an argument", "fun g(s: String, n: Int): String = s + n\nfun f(a: Int): String = try { g(when (a) { 1 -> \"one\"; 2 -> \"three\"; else -> throw IllegalStateException(\"x$a\") }, a) + listOf(when { a < 2 -> 1.5; a < 4 -> 2.5; else -> error(\"n\") }) } catch (e: IllegalStateException) { \"E \" + e.message }", [(1, "one1[1.5]"), (2, "three2[2.5]"), (3, "E x3")]),
    ("branches: a declared subject", "fun f(a: Int): String { val (x, y) = when (val s = a * 2) { 2 -> s to \"p\"; 4 -> s + 1 to \"q\"; else -> error(\"n\") }; return \"$x$y\" }", [(1, "2p"), (2, "5q")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void APair_HasTheTypesKotlincGivesIt(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  [TestCase("fun f(a: Int): String { val (x, y) = if (a > 1) { val t = a * 2; t to \"p\" } else { a to \"q\" }; return \"$x$y\" }", "statements")]
  public void BranchesWithStatements_AreRefusedByName(string source, string message)
    => Assert.That(() => KotlinOutcomes.Import(source), Throws.InvalidOperationException.With.Message.Contains(message));
}
