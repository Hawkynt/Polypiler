using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>A value that always throws where a statement stores it, <c>v = error("…")</c> (#4503): the statement is the throw, after what Kotlin evaluates before it. The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinThrowingValuesTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("branch of an if, val", "fun g0(i: Int): Int { val v: Int; if (i > 2) { v = error(\"bad $i\") } else { v = 3 }; return v }\nfun f(a: Int): String = try { \"${g0(a)}\" } catch (e: IllegalStateException) { \"${e.message}\" }", [(1, "3"), (3, "bad 3")]),
    ("initializer with a type", "fun f(a: Int): String { var s = \"-\"; try { if (a > 1) { val v: Int = error(\"x$a\"); s += v }; s += \"k\" } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s }", [(1, "-k"), (2, "-!x2")]),
    ("throw as an assigned value", "fun f(a: Int): String { var s = \"-\"; var v = 0; try { if (a > 1) v = throw IllegalStateException(\"t\"); s += v } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s }", [(1, "-0"), (2, "-!t")]),
    ("throw as an initializer", "fun f(a: Int): String { var s = \"-\"; try { if (a > 1) { val v: Int = throw IllegalStateException(\"t\"); s += v }; s += \"k\" } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s }", [(1, "-k"), (2, "-!t")]),
    ("a global", "var gl4: Int = 4\nfun f(a: Int): String { gl4 = 4; var s = \"-\"; try { if (a > 1) gl4 = error(\"g\"); s += \"k\" } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s + gl4 }", [(1, "-k4"), (2, "-!g4")]),
    ("an element, its index first", "var lg5 = \"\"\nfun ix5(i: Int): Int { lg5 += \"i$i\"; return i }\nfun f(a: Int): String { lg5 = \"\"; var s = \"-\"; val xs = intArrayOf(7, 8); try { if (a > 1) xs[ix5(1)] = error(\"e\"); s += \"k\" } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s + lg5 + xs[1] }", [(1, "-k8"), (2, "-!ei18")]),
    ("an element of a list", "fun f(a: Int): String { var s = \"-\"; val xs = mutableListOf(7, 8); try { if (a > 1) xs[1] = error(\"e\"); s += \"k\" } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s + xs }", [(1, "-k[7, 8]"), (2, "-!e[7, 8]")]),
    ("an entry of a map", "fun f(a: Int): String { var s = \"-\"; val m = mutableMapOf(\"a\" to 1); try { if (a > 1) m[\"a\"] = error(\"e\"); s += \"k\" } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s + m }", [(1, "-k{a=1}"), (2, "-!e{a=1}")]),
    ("a property, its receiver first", "class Bx8(var q: Int)\nvar lg8 = \"\"\nfun rc8(b: Bx8): Bx8 { lg8 += \"r\"; return b }\nfun f(a: Int): String { lg8 = \"\"; var s = \"-\"; val b = Bx8(5); try { if (a > 1) rc8(b).q = error(\"e\"); s += \"k\" } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s + lg8 + b.q }", [(1, "-k5"), (2, "-!er5")]),
    ("a compound assignment", "fun f(a: Int): String { var s = \"-\"; var t = \"q\"; try { if (a > 1) t += error(\"e\"); s += \"k\" } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s + t }", [(1, "-kq"), (2, "-!eq")]),
    ("a string variable", "fun f(a: Int): String { var s = \"-\"; var t = \"q\"; try { if (a > 1) t = error(\"e\"); s += t } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s }", [(1, "-q"), (2, "-!e")]),
    ("a nullable variable", "fun f(a: Int): String { var s = \"-\"; var t: Int? = 5; try { if (a > 1) t = error(\"e\"); s += t } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s }", [(1, "-5"), (2, "-!e")]),
    ("an object variable", "class Ob12(val q: Int)\nfun f(a: Int): String { var s = \"-\"; var t = Ob12(3); try { if (a > 1) t = error(\"e\"); s += t.q } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s }", [(1, "-3"), (2, "-!e")]),
    ("an operand of a coalesce", "fun f(a: Int): String { var s = \"-\"; val n: Int? = if (a > 1) null else 4; try { val v: Int = n ?: error(\"e\"); s += v } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s }", [(1, "-4"), (2, "-!e")]),
    ("an expression body", "fun g15(a: Int): Int = error(\"b$a\")\nfun f(a: Int): String { var s = \"-\"; try { s += g15(a) } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s }", [(1, "-!b1")]),
    ("return", "fun g16(a: Int): Int { if (a > 1) return error(\"b$a\"); return 3 }\nfun f(a: Int): String { var s = \"-\"; try { s += g16(a) } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s }", [(1, "-3"), (2, "-!b2")]),
    ("in a member, a field", "class Mb17 { var q = 2; fun set(a: Int) { if (a > 1) q = error(\"e\") } }\nfun f(a: Int): String { var s = \"-\"; val m = Mb17(); try { m.set(a); s += \"k\" } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s + m.q }", [(1, "-k2"), (2, "-!e2")]),
    ("after an operand with an effect", "var lg18 = \"\"\nfun ix18(i: Int): Int { lg18 += \"i$i\"; return i }\nfun f(a: Int): String { lg18 = \"\"; var s = \"-\"; var v = 0; try { if (a > 1) v = error(\"m${ix18(3)}\"); s += v } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s + lg18 }", [(1, "-0"), (2, "-!m3i3")]),
    ("a function of the program", "object Ho76 { fun error(m: String): Int = m.length\n  fun t(a: Int): String { var v = 0; v = error(\"abc\"); val w: Int = error(\"abcd\"); return \"$v$w$a\" } }\nfun f(a: Int): String = Ho76.t(a)", [(1, "341")]),
    ("in a lambda", "fun f(a: Int): String { var s = \"-\"; try { listOf(1, 2).forEach { var v = it; if (it == a) v = error(\"l$it\"); s += v } } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s }", [(2, "-1!l2"), (9, "-12")]),
    ("an initializer in a lambda", "fun f(a: Int): String { var s = \"-\"; try { listOf(1, 2).forEach { if (it == a) { val v: Int = error(\"l$it\"); s += v }; s += it } } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s }", [(2, "-1!l2"), (9, "-12")]),
    ("an initializer ends a function", "fun g79(a: Int): Int { val v: Int = error(\"x$a\"); return v }\nfun f(a: Int): String { var s = \"-\"; try { s += g79(a) } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s }", [(1, "-!x1")]),
    ("a local function", "fun f(a: Int): String { var s = \"-\"; fun h(): Int { var q = 1; if (a > 1) q = error(\"h\"); return q }; try { s += h() } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s }", [(1, "-1"), (2, "-!h")]),
    ("an element of a list of a field", "class Bx81(val l: MutableList<Int>)\nfun f(a: Int): String { var s = \"-\"; val b = Bx81(mutableListOf(1)); try { if (a > 1) b.l[0] = error(\"e\"); s += \"k\" } catch (e: IllegalStateException) { s += \"!${e.message}\" }; return s + b.l }", [(1, "-k[1]"), (2, "-!e[1]")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void TheStatement_IsTheThrow(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

}
