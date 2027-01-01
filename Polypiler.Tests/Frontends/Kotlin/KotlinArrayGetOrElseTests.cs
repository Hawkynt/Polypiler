using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary><c>getOrElse</c> of an array (#4502), whose default may be of a supertype of the elements, null, or none at all. The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinArrayGetOrElseTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("a wider class", "open class A54 { open fun n() = \"A\" }\nclass B54 : A54() { override fun n() = \"B\" }\nfun f(a: Int): String { val l = arrayOf(B54()); val x: A54 = l.getOrElse(a) { A54() }; return x.n() }", [(0, "B"), (1, "A"), (-1, "A")]),
    ("a wider class, no type", "open class A55 { open fun n() = \"A\" }\nclass B55 : A55() { override fun n() = \"B\" }\nfun f(a: Int): String { val l = arrayOf(B55()); val x = l.getOrElse(a) { A55() }; return x.n() }", [(0, "B"), (1, "A")]),
    ("a default that may be null", "open class A56 { open fun n() = \"A\" }\nclass B56 : A56() { override fun n() = \"B\" }\nfun f(a: Int): String { val l = arrayOf(B56()); val x = l.getOrElse(a) { null }; return x?.n() ?: \"none\" }", [(0, "B"), (1, "none")]),
    ("an Int array", "fun f(a: Int): String { val l = intArrayOf(5); return \"${l.getOrElse(a) { it * 10 }}\" }", [(0, "5"), (1, "10"), (-1, "-10")]),
    ("throws", "fun f(a: Int): String { val l = arrayOf(\"x\"); return try { l.getOrElse(a) { error(\"no $it\") } } catch (e: IllegalStateException) { \"${e.message}\" } }", [(0, "x"), (1, "no 1")]),
    ("leaves", "fun f(a: Int): String { val l = arrayOf(\"x\"); val y = l.getOrElse(a) { return \"gone\" }; return y }", [(0, "x"), (1, "gone")]),
    ("an ignored index", "fun f(a: Int): String { val l = arrayOf(\"x\"); return l.getOrElse(a) { _ -> \"d\" } }", [(0, "x"), (1, "d")]),
    ("of chars", "fun f(a: Int): String { val l = charArrayOf('x'); return \"${l.getOrElse(a) { '-' }}\" }", [(0, "x"), (1, "-")]),
    ("evaluated in order", "var lg62 = \"\"\nfun ar62(): IntArray { lg62 += \"a\"; return intArrayOf(3) }\nfun ix62(i: Int): Int { lg62 += \"i\"; return i }\nfun f(a: Int): String { lg62 = \"\"; val v = ar62().getOrElse(ix62(a)) { lg62 += \"d\"; 8 }; return \"$v$lg62\" }", [(0, "3ai"), (1, "8aid")]),
    ("branches", "fun f(a: Int): String { val l = arrayOf(\"x\"); return l.getOrElse(a) { if (it > 1) \"big\" else \"small\" } }", [(0, "x"), (1, "small"), (2, "big")]),
    ("a default of a narrower class", "open class A83 { open fun n() = \"A\" }\nclass B83 : A83() { override fun n() = \"B\" }\nfun f(a: Int): String { val l = arrayOf<A83>(A83()); val x = l.getOrElse(a) { B83() }; return x.n() }", [(0, "A"), (1, "B")]),
    ("null for a number", "fun f(a: Int): String { val l = arrayOf(\"x\"); val x = l.getOrElse(a) { null }; return \"$x\" }", [(0, "x"), (1, "null")]),
    ("null of a list", "fun f(a: Int): String { val l = listOf(\"x\"); val x = l.getOrElse(a) { null }; return \"$x\" }", [(0, "x"), (1, "null")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void TheDefault_HasTheTypeKotlinInfers(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

}
