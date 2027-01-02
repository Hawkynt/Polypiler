using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The collections, pairs and imports of several files of the Kotlin frontend (#2364): what a snippet
/// computes in the interpreter, the uses outside the subset refused with the code of their family,
/// and the files imported together. The fixture <c>Collections.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinCollectionsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  [TestCase("fun f(a: Int): Int = listOf(1, 2, a).size", 0, "3")]
  [TestCase("fun f(a: Int): Int = listOf(5, 6, 7)[a]", 1, "6")]
  [TestCase("fun f(a: Int): Int = listOf(5, 6, 7)[a]", 3, "trap: index out of range")]
  [TestCase("fun f(a: Int): Int = listOf(5, 6, 7)[a]", -1, "trap: index out of range")]
  [TestCase("fun f(a: Int): Int = listOf(5, 6, 7).get(a)", 2, "7")]
  [TestCase("fun f(a: Int): Int = listOf(5, 6, 7).getOrNull(a) ?: -1", 3, "-1")]
  [TestCase("fun f(a: Int): Int = listOf(5, 6, 7).getOrNull(a) ?: -1", 0, "5")]
  [TestCase("fun f(a: Int): Int = listOf(5, 6, 7).getOrNull(a) ?: -1", -1, "-1")]
  [TestCase("fun f(a: Int): Int = (if (a > 0) listOf(a) else emptyList()).first()", 4, "4")]
  [TestCase("fun f(a: Int): Int = (if (a > 0) listOf(a) else emptyList()).first()", 0, "trap: key not found")]
  [TestCase("fun f(a: Int): Int = (if (a > 0) listOf(a, 9) else emptyList()).last()", 0, "trap: key not found")]
  [TestCase("fun f(a: Int): Int = (if (a > 0) listOf(a, 9) else emptyList()).lastOrNull() ?: -2", 0, "-2")]
  [TestCase("fun f(a: Int): Int = (if (a > 0) listOf(a, 9) else emptyList()).firstOrNull() ?: -2", 3, "3")]
  [TestCase("fun f(a: Int): Int = listOf(\"a\", \"b\").indexOf(if (a > 0) \"b\" else \"c\")", 1, "1")]
  [TestCase("fun f(a: Int): Int = listOf(\"a\", \"b\").indexOf(if (a > 0) \"b\" else \"c\")", 0, "-1")]
  [TestCase("fun f(a: Int): Int = listOf(1, 2).lastIndex + a", 0, "1")]
  [TestCase("fun f(a: Int): Boolean = listOf(1, 2).isEmpty() || emptyList<Long>().isNotEmpty()", 0, "false")]
  [TestCase("fun f(a: Int): Int { val l = mutableListOf<Int>(); l.add(a); l += 4; l.add(7); return l.removeAt(1) * 10 + l.size }", 1, "42")]
  [TestCase("fun f(a: Int): Int { val l = mutableListOf(1, 2); return l.removeAt(a) }", 2, "trap: index out of range")]
  [TestCase("fun f(a: Int): Boolean { val l = mutableListOf(1, 2); return l.remove(a) }", 2, "true")]
  [TestCase("fun f(a: Int): Boolean { val l = mutableListOf(1, 2); return l.remove(a) }", 3, "false")]
  [TestCase("fun f(a: Int): Int { val l = mutableListOf(1, 2); l -= a; return l.size }", 1, "1")]
  [TestCase("fun f(a: Int): Int { val l = mutableListOf(1, 2); l[a] = 5; return l[0] + l[1] }", 1, "6")]
  [TestCase("fun f(a: Int): Int { val l = mutableListOf(1, 2); l[a] = 5; return l[0] }", 2, "trap: index out of range")]
  [TestCase("fun f(a: Int): Int { val l = mutableListOf(1, 2); l[a] *= 5; return l[0] + l[1] }", 0, "7")]
  [TestCase("fun f(a: Int): Int { val l = mutableListOf(1, 2); return l.set(a, 9) + l[a] }", 1, "11")]
  [TestCase("fun f(a: Int): Int { val l = mutableListOf(1, 2); l.clear(); return l.size + a }", 3, "3")]
  [TestCase("fun f(a: Int): Int { var t = 0; for (x in listOf(1, 2, 3)) t = t * 10 + x; return t + a }", 0, "123")]
  [TestCase("fun f(a: Int): Int { val l = mutableListOf(1, 2); var t = 0; for (x in l) { t += x; if (x == a) l.add(5) }; return t }", 1, "trap: collection modified")]
  [TestCase("fun f(a: Int): Int { val l = mutableListOf(1, 2); var t = 0; for (x in l) { t += x; if (x == a) l.add(5) }; return t }", 3, "3")]
  [TestCase("fun f(a: Int): Int { var t = 0; for (x in setOf(3, 1, 3, 2)) t = t * 10 + x; return t + a }", 0, "312")]
  [TestCase("fun f(a: Int): Boolean = a in setOf(1, 2)", 2, "true")]
  [TestCase("fun f(a: Int): Boolean = a !in listOf(1, 2)", 2, "false")]
  [TestCase("fun f(a: Int): Boolean = \"k$a\" in mapOf(\"k1\" to 1)", 1, "true")]
  [TestCase("fun f(a: Int): Int { val s = mutableSetOf(1); val x = s.add(a); val y = s.remove(1); return (if (x) 10 else 0) + (if (y) 1 else 0) + s.size * 100 }", 1, "1")]
  [TestCase("fun f(a: Int): Int { val s = LinkedHashSet<Int>(); s += a; s += a; s -= 7; return s.size }", 3, "1")]
  [TestCase("fun f(a: Int): Int { val m = mutableMapOf(\"a\" to 1); m[\"b\"] = a; m.put(\"a\", 5); return (m[\"a\"] ?: 0) + (m[\"b\"] ?: 0) + (m[\"c\"] ?: 100) }", 2, "107")]
  [TestCase("fun f(a: Int): Int = mapOf(1 to 2).getValue(a)", 1, "2")]
  [TestCase("fun f(a: Int): Int = mapOf(1 to 2).getValue(a)", 2, "trap: key not found")]
  [TestCase("fun f(a: Int): Int = mapOf(1 to 2).getOrDefault(a, 7)", 2, "7")]
  [TestCase("fun f(a: Int): Boolean { val m = LinkedHashMap<Int, String>(); m[a] = \"x\"; return m.remove(a) == \"x\" && m.isEmpty() && !m.containsKey(a) }", 1, "true")]
  [TestCase("fun f(a: Int): String { val m = mutableMapOf(2 to \"b\", 1 to \"a\"); var t = \"\"; for (k in m.keys) t += k; for (v in m.values) t += v; return t + a }", 0, "21ba0")]
  [TestCase("fun f(a: Int): String = \"${listOf(1, a)}${setOf(\"x\")}${mapOf(1 to true)}${emptyMap<Int, Int>()}\"", 2, "[1, 2][x]{1=true}{}")]
  [TestCase("fun f(a: Int): String = listOf(listOf(a), emptyList()).toString()", 2, "[[2], []]")]
  [TestCase("fun f(a: Int): Boolean = listOf(1, a) == listOf(1, 2)", 2, "true")]
  [TestCase("fun f(a: Int): Boolean = listOf(1, a) != listOf(1, 2)", 2, "false")]
  [TestCase("fun f(a: Int): Boolean = listOf(1, a) == listOf(1)", 1, "false")]
  [TestCase("fun f(a: Int): Boolean { val l = listOf(a); return l === l }", 1, "true")]
  [TestCase("fun f(a: Int): Boolean = setOf(1, a) == setOf(a, 1)", 2, "true")]
  [TestCase("fun f(a: Int): Boolean = setOf(1, a) == setOf(1, 3)", 2, "false")]
  [TestCase("fun f(a: Int): Boolean = mapOf(1 to a) == mapOf(1 to 2)", 2, "true")]
  [TestCase("fun f(a: Int): Boolean = mapOf(1 to a) == mapOf(2 to a)", 2, "false")]
  [TestCase("fun f(a: Int): Boolean = mapOf(1 to a) == mapOf(1 to 3)", 2, "false")]
  [TestCase("fun f(a: Int): Boolean = listOf(0.0) == listOf(if (a > 0) -0.0 else 0.0)", 1, "false")]
  [TestCase("fun f(a: Int): Boolean = listOf(Double.NaN, a.toDouble()) == listOf(Double.NaN, 1.0)", 1, "true")]
  [TestCase("data class P(val x: Int)\nfun f(a: Int): Int = listOf(P(1), P(a)).indexOf(P(2))", 2, "1")]
  [TestCase("data class P(val x: Int)\nfun f(a: Int): Boolean = P(a) in listOf(P(2))", 3, "false")]
  [TestCase("data class P(val l: List<Int>)\nfun f(a: Int): Boolean = P(listOf(a)) == P(mutableListOf(1))", 1, "true")]
  [TestCase("data class P(val l: List<P>)\nfun f(a: Int): Boolean = P(listOf(P(emptyList()))) == P(List2(a))\nfun List2(a: Int): List<P> = if (a > 0) listOf(P(emptyList())) else emptyList()", 1, "true")]
  [TestCase("fun f(a: Int): Int { val l = mutableListOf(1, a); val c = l.toList(); l.add(3); return c.size * 10 + l.toSet().size }", 1, "22")]
  [TestCase("fun f(a: Int): Int { val c = ArrayList(setOf(1, a)); return c.size }", 2, "2")]
  [TestCase("fun f(a: Int): Int { val c = ArrayList<Int>(16); c.add(a); return c.size }", 2, "1")]
  [TestCase("fun f(a: Int): Int { val c = LinkedHashSet(listOf(1, a, 1)); return c.size }", 2, "2")]
  [TestCase("fun f(a: Int): Int { val c = LinkedHashMap<String, Int>(); c[\"$a\"] = a; return c.size }", 2, "1")]
  [TestCase("class S { val items = ArrayList<Int>() }\nfun f(a: Int): Int { val s = S(); s.items += a; s.items.add(a); return s.items.size }", 2, "2")]
  [TestCase("fun f(a: Int): Int { val l: kotlin.collections.List<Int> = ArrayList<Int>(); val k: java.util.ArrayList<Int> = ArrayList(); val m: kotlin.Int = a; return l.size + k.size + m }", 2, "2")]
  [TestCase("fun f(a: Int): Int { val t: Triple<Int, Int, Int> = Triple(a, 2, 3); return t.first + t.third }", 1, "4")]
  [TestCase("fun f(a: Int): Int { val q: Pair<Int, Int>? = 1 to a; return q!!.second }", 5, "5")]
  [TestCase("fun f(a: Int): Int { val l: List<Int>? = listOf(); return l!!.size + a }", 5, "5")]
  [TestCase("fun f(a: Int): Int = mapOf(Pair(1, a)).getValue(1)", 6, "6")]
  [TestCase("fun f(a: Int): Int { val m: Map<Int, Int> = LinkedHashMap(); return m.size + a }", 6, "6")]
  [TestCase("fun f(a: Int): Int { val s = mutableSetOf(a); val m = mutableMapOf(a to a); s.clear(); m.clear(); return s.size + m.size }", 6, "0")]
  [TestCase("fun f(a: Int): Int = mapOf(1 to 7).get(a) ?: 0", 1, "7")]
  [TestCase("data class D(val n: String?, val c: Char, val e: Char?)\nfun f(a: Int): String { val d = D(if (a > 0) \"x\" else null, 'q', null); return \"$d ${d.c} ${d.copy(e = 'r')}\" }", 1, "D(n=x, c=q, e=null) q D(n=x, c=q, e=r)")]
  public void Collections_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f(a: Int): Int { val (x, y) = a to 2L; return x + y.toInt() }", 1, "3")]
  [TestCase("fun f(a: Int): Int { val p: Pair<Long, Int> = 5L to a; return p.first.toInt() + p.second }", 1, "6")]
  [TestCase("fun f(a: Int): Int { val t = Triple(a, \"x\", true); val (x, y, z) = t; return x + y.length + (if (z) 10 else 0) }", 1, "12")]
  [TestCase("fun f(a: Int): Boolean = (1 to a) == Pair(1, 2)", 2, "true")]
  [TestCase("fun f(a: Int): Boolean = (1 to a) != Pair(1, 2)", 2, "false")]
  [TestCase("fun f(a: Int): String = \"${a to listOf(1)} ${Triple(1, 'c'.code, \"s\")}\"", 2, "(2, [1]) (1, 99, s)")]
  [TestCase("fun g(a: Int): Pair<Int, Float> = if (a < 0) 0 to 1f else a to 0.5f\nfun f(a: Int): Int = g(a).first", 3, "3")]
  [TestCase("fun f(a: Int): Int = listOf(1 to 2, a to 3).size", 3, "2")]
  [TestCase("fun f(a: Int): Int { val p = Pair(a, a); val q: Pair<Int, Int>? = if (a > 0) p else null; return q?.second ?: -1 }", 2, "2")]
  public void Pairs_AreDataClasses(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  /// <summary>
  /// A list of optional numbers is one of the IR (#2676): a null element falls back, a number is read as it is;
  /// getOrNull, firstOrNull and lastOrNull give the element itself, null alike for an absent and a null one (#3826).
  /// </summary>
  [TestCase("fun f(a: Int): Int { val l: List<Int?> = listOf(null, a); return (l[0] ?: 5) + (l[1] ?: 0) + l.size }", 3, "10")]
  [TestCase("fun f(a: Int): Boolean { val l: List<Int?> = listOf(a, null); return l[1] == null }", 3, "true")]
  [TestCase("fun f(a: Int): Int { val l: List<Int?> = listOf(null, 7); return l.getOrNull(a) ?: -1 }", 0, "-1")]
  [TestCase("fun f(a: Int): Int { val l: List<Int?> = listOf(null, 7); return l.getOrNull(a) ?: -1 }", 1, "7")]
  [TestCase("fun f(a: Int): Int { val l: List<Int?> = listOf(null, 7); return l.getOrNull(a) ?: -1 }", 2, "-1")]
  [TestCase("fun f(a: Int): Int { val l: List<Int?> = listOf(null, 7); return l.getOrNull(a) ?: -1 }", -1, "-1")]
  [TestCase("fun f(a: Int): String { val l: List<Int?> = listOf(a, null); return \"${l.getOrNull(0)} ${l.getOrNull(1)} ${l.getOrNull(2)}\" }", 4, "4 null null")]
  [TestCase("fun f(a: Int): Int { val l: List<Int?> = listOf(null, a); return (l.firstOrNull() ?: -1) + (l.lastOrNull() ?: -10) }", 3, "2")]
  [TestCase("fun f(a: Int): Int { val l: List<Int?> = if (a > 0) listOf(a) else listOf(); return l.firstOrNull() ?: -1 }", 0, "-1")]
  [TestCase("fun f(a: Int): Int { val l: List<Int?> = listOf(a, null); return l.lastOrNull() ?: -1 }", 5, "-1")]
  [TestCase("fun f(a: Int): Int { val size = \"$a 2\".split(' ').map { it.toIntOrNull()?.takeIf { v -> v > 0 } }; return (size.getOrNull(1) ?: 1) * (size.getOrNull(2) ?: 1) }", 3, "2")]
  public void ListsOfOptionalNumbers_AreLists(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("typealias W = UShort\nfun f(): Int { val l = listOf<Char>(); return 0 }", "PLY1640")]
  [TestCase("typealias W = UShort\nfun f(a: List<Char>): Int = 0", "PLY1640")]
  [TestCase("typealias W = UShort\nfun f(): Int = listOf('a').size", "PLY1640")]
  [TestCase("fun f(a: List<Boolean?>): Int = 0", "PLY1640")]
  [TestCase("fun f(a: Set<Double>): Int = 0", "PLY1640")]
  [TestCase("class Q(val x: Int) {\n  override fun equals(other: Any?): Boolean = other is Q\n  override fun hashCode(): Int = 1\n}\nfun f(a: Int): Int = setOf(Q(a)).size", "PLY1640")]
  [TestCase("fun f(a: HashMap<Int, Int>): Int = 0", "")]
  [TestCase("fun f(): Int = HashSet<Int>().size", "")]
  [TestCase("fun f(): Int = hashMapOf<Int, Int>().size", "")]
  [TestCase("fun f(): Int { val l = listOf(); return 0 }", "PLY1640")]
  [TestCase("fun f(): Int { val l = emptySet(); return 0 }", "PLY1640")]
  [TestCase("fun f(): Int { val l = emptyMap(); return 0 }", "PLY1640")]
  [TestCase("fun f(): Int { val l = ArrayList(); return 0 }", "PLY1640")]
  [TestCase("fun f(): Int { val l = LinkedHashSet(); return 0 }", "PLY1640")]
  [TestCase("fun f(): Int { val l = LinkedHashMap<Int, Int>(); return l.size }", "")]
  [TestCase("fun f(): Int { val l = LinkedHashMap(); return 0 }", "PLY1640")]
  [TestCase("fun f(n: Int): Int { val l = ArrayList<Int>(n); return 0 }", "PLY1630")]
  [TestCase("fun f(): Int { val l = mapOf(1); return 0 }", "PLY1630")]
  [TestCase("fun f(): Int { val l = listOf(a = 1); return 0 }", "PLY1630")]
  [TestCase("fun f(): Int { val p = Pair(first = 1, second = 2); return 0 }", "PLY1630")]
  [TestCase("typealias W = UShort\nfun f(): Int = 'a' to 1 == 'a' to 1", "PLY1640")]
  [TestCase("fun f(): Int { val (a, b, c) = 1 to 2; return a }", "PLY1630")]
  [TestCase("fun f(): Int { var l = listOf(1); l += 2; return l.size }", "PLY1620")]
  [TestCase("fun f(): Int { val s = setOf(1); s[0] = 1; return 0 }", "PLY1620")]
  [TestCase("fun f(): Int { val m = mutableMapOf(1 to 2); m[1] += 1; return 0 }", "PLY1620")]
  [TestCase("fun f(): Int = listOf(1).shuffled().size", "PLY1620")]
  [TestCase("fun f(): Int = setOf(1).get(0)", "PLY1620")]
  [TestCase("fun f(): Int = mapOf(1 to 1).add(0)", "PLY1620")]
  [TestCase("fun f(): Int { val m = mapOf(1 to 1); val k = m.keys; return k.size }", "PLY1620")]
  [TestCase("fun f(): Int { for (e in mapOf(1 to 1)) { }; return 0 }", "PLY1610")]
  [TestCase("fun f(): Boolean = listOf(1) == listOf(1L)", "PLY1640")]
  [TestCase("fun f(): Boolean = 1 in 2", "PLY1610")]
  [TestCase("fun f(a: Map<Int, Set<Int>>): Int = (a[1] ?: setOf()).size", "PLY1640")]
  [TestCase("fun f(a: Foo<Int>): Int = 0", "PLY1640")]
  [TestCase("fun f(): Int = emptyList(1).size", "PLY1630")]
  [TestCase("fun f(): Int = LinkedHashMap<Int>().size", "PLY1640")]
  [TestCase("fun f(): Int = setOf(1).lastIndex", "PLY1630")]
  [TestCase("fun f(): Int = listOf(1).keys.size", "PLY1630")]
  [TestCase("fun f(): Int = mapOf(1 to 2).toList().size", "PLY1620")]
  public void UseOutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    if (code.Length == 0) {
      Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
      return;
    }

    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }

  [Test]
  public void FilesImportedTogether_SeeEachOthersDeclarations() {
    var result = KotlinFrontend.Import([
      new KotlinSource("Main.kt", "package p\nfun f(a: Int): Int = twice(Size(a, 3)).w"),
      new KotlinSource("Size.kt", "package p\ndata class Size(val w: Int, val h: Int)\nfun twice(s: Size): Size = Size(s.w * 2, s.h * 2)")
    ]);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    Assert.Multiple(() => {
      Assert.That(result.Module!.Name, Is.EqualTo("Main"));
      Assert.That(PrototypeFixture.InterpretedOutcome(result.Module, new PrototypeCall("f", [5])), Is.EqualTo("10"));
    });
  }

  [Test]
  public void ADiagnostic_NamesTheFileItIsIn() {
    var result = KotlinFrontend.Import([
      new KotlinSource("Main.kt", "fun f(a: Int): Int = g(a)"),
      new KotlinSource("Other.kt", "fun g(a: Int): Int = 1\n\nfun h(): Int = undeclared")
    ]);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Single().File, Is.EqualTo("Other.kt"));
      Assert.That(result.Diagnostics.Single().Line, Is.EqualTo(3));
    });
  }

  [Test]
  public void ASyntaxError_NamesTheFileItIsIn() {
    var result = KotlinFrontend.Import([new KotlinSource("Main.kt", "fun f(): Int = 1"), new KotlinSource("Broken.kt", "fun g(: Int = 1"), new KotlinSource("Lexed.kt", "val s = \"open")]);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.File), Is.EqualTo(new[] { "Broken.kt", "Lexed.kt" }));
    });
  }

  [Test]
  public void ATemplateOfAnotherFile_KeepsItsFile() {
    var result = KotlinFrontend.Import([new KotlinSource("Main.kt", "fun f(): Int = 1"), new KotlinSource("Other.kt", "fun g(a: Int): String = \"${a +}\"")]);
    Assert.That(result.Diagnostics.Single().File, Is.EqualTo("Other.kt"));
  }

  [Test]
  public void AnImportOfNoFile_IsAnError() {
    Assert.Multiple(() => {
      Assert.That(() => KotlinFrontend.Import(Array.Empty<KotlinSource>()), Throws.ArgumentException);
      Assert.That(() => KotlinFrontend.Import((KotlinSource[])null!), Throws.ArgumentNullException);
      Assert.That(() => new KotlinSource(null!, ""), Throws.ArgumentNullException);
      Assert.That(() => new KotlinSource("a.kt", null!), Throws.ArgumentNullException);
    });
  }

}
