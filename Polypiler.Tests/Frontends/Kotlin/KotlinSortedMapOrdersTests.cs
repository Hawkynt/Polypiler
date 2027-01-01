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
/// <c>toSortedMap</c> with any comparator, and its result returned or held as a <c>Map</c> (#4838): the order, the keys
/// that merge, and the lookups of a map of the natural order or its reverse.
/// </summary>
[TestFixture]
public sealed class KotlinSortedMapOrdersTests {

  /// <summary>The snippets, each with what <c>f(1)</c> gives under <c>kotlinc</c> 2.4.21 on JDK 27.</summary>
  private static readonly TestCaseData[] _snippets = [
    new TestCaseData("fun g(m: Map<Int, String>): Map<Int, String> = m.toSortedMap(compareByDescending { it })\n\nfun f(a: Int): String { val s = g(mapOf(a to \"x\", 9 to \"y\", -4 to \"z\")); return \"$s ${s[9]} ${s.keys.toList()} ${1 in s} ${s + (20 to \"n\")} ${s == mapOf(9 to \"y\", -4 to \"z\", 1 to \"x\")}\" }", "{9=y, 1=x, -4=z} y [9, 1, -4] true {9=y, 1=x, -4=z, 20=n} true").SetArgDisplayNames("descending integers returned"),
    new TestCaseData("fun g(m: Map<String, Int>): Map<String, Int> {\n  if (m.isEmpty()) return m\n  return m.toSortedMap()\n}\n\nfun f(a: Int): String = \"${g(mapOf(\"b\" to a, \"B\" to 2, \"a\" to 3))} ${g(emptyMap())}\"", "{B=2, a=3, b=1} {}").SetArgDisplayNames("natural returned by return"),
    new TestCaseData("class C(m: Map<String, Int>) {\n  val s: Map<String, Int> = m.toSortedMap()\n  var t: Map<String, Int>? = null\n}\n\nfun f(a: Int): String { val c = C(mapOf(\"b\" to a, \"a\" to 2)); return \"${c.s} ${c.s[\"b\"]} ${c.t}\" }", "{a=2, b=1} 1 null").SetArgDisplayNames("held in a property"),
    new TestCaseData("fun f(a: Int): String = \"${mapOf(\"ccc\" to a, \"b\" to 2, \"aa\" to 3, \"d\" to 4).toSortedMap(compareBy { it.length })}\"", "{b=4, aa=3, ccc=1}").SetArgDisplayNames("a selector of the key"),
    new TestCaseData("fun f(a: Int): String {\n  val s = mapOf(\"ccc\" to a, \"b\" to 2, \"aa\" to 3, \"d\" to 4).toSortedMap(compareByDescending { it.length })\n  return \"$s ${s.size} ${s.values.toList()} ${s.mapValues { (k, v) -> k + v }}\"\n}", "{ccc=1, aa=3, b=4} 3 [1, 3, 4] {ccc=ccc1, aa=aa3, b=b4}").SetArgDisplayNames("a selector descending, in a val"),
    new TestCaseData("fun f(a: Int): String = \"${mapOf(\"ccc\" to a, \"b\" to 2, \"aa\" to 3, \"d\" to 4).toSortedMap(compareBy<String> { it.length }.thenByDescending { it })}\"", "{d=4, b=2, aa=3, ccc=1}").SetArgDisplayNames("two selectors"),
    new TestCaseData("fun f(a: Int): String { val c = Comparator<Int> { x, y -> (x % 10) - (y % 10) }; return \"${mapOf(21 to a, 13 to 2, 41 to 3, 5 to 4).toSortedMap(c)}\" }", "{21=3, 13=2, 5=4}").SetArgDisplayNames("a comparator held"),
    new TestCaseData("fun f(a: Int): String = \"${mapOf(21 to a, 13 to 2, 41 to 3).toSortedMap { x, y -> y - x }}\"", "{41=3, 21=1, 13=2}").SetArgDisplayNames("a comparator lambda"),
    new TestCaseData("fun g(m: Map<String, Int>): Map<String, Int> = m.toSortedMap(compareByDescending { key -> key })\n\nfun f(a: Int): String = \"${g(mapOf(\"b\" to a, \"B\" to 2, \"c\" to 3))}\"", "{c=3, b=1, B=2}").SetArgDisplayNames("identity by name"),
    new TestCaseData("fun g(m: Map<Long, Int>): Map<Long, Int> = m.toSortedMap(compareBy { it })\n\nfun f(a: Int): String = \"${g(mapOf(5L to a, -2L to 2, 9000000000L to 3))}\"", "{-2=2, 5=1, 9000000000=3}").SetArgDisplayNames("identity ascending"),
    new TestCaseData("enum class E { A, B, C }\n\nfun f(a: Int): String = \"${mapOf(true to a, false to 2).toSortedMap()} ${mapOf(E.C to a, E.A to 2).toSortedMap()} ${mapOf(E.A to a, E.C to 2).toSortedMap(compareByDescending { it })}\"", "{false=2, true=1} {A=2, C=1} {C=2, A=1}").SetArgDisplayNames("booleans and enums"),
    new TestCaseData("var n = 0\nfun m(): Map<Int, Int> { n++; return mapOf(1 to n, 2 to n) }\nfun c(): Comparator<Int> { n += 10; val k = n; return Comparator { x, y -> if (k > 10) y - x else x - y } }\n\nfun f(a: Int): String = \"${m().toSortedMap(c())} $n\"", "{2=1, 1=1} 11").SetArgDisplayNames("the receiver before the comparator"),
    new TestCaseData("fun g(m: Map<String, Int>?): Map<String, Int>? = m?.toSortedMap()\n\nfun f(a: Int): String = \"${g(mapOf(\"b\" to a, \"a\" to 2))} ${g(null)}\"", "{a=2, b=1} null").SetArgDisplayNames("a nullable Map returned"),
    new TestCaseData("fun g(l: List<Int>): Map<Int, List<Int>> {\n  val m = mutableMapOf<Int, MutableList<Int>>()\n  for (x in l) m.getOrPut(x / 10) { mutableListOf() }.add(x)\n  return m.toSortedMap(compareByDescending { it })\n}\n\nfun f(a: Int): String = \"${g(listOf(a, 25, 11, 27)).filterKeys { it != 1 }.mapValues { (k, v) -> \"$k:${v.size}\" }}\"", "{2=2:2, 0=0:1}").SetArgDisplayNames("grouped and filtered"),
    new TestCaseData("fun g(m: Map<Int, Int>): Map<Int, Int> = m.toSortedMap(compareByDescending { it })\n\nfun f(a: Int): String = \"${g(emptyMap())} ${g(mapOf(a to a))}\"", "{} {1=1}").SetArgDisplayNames("an empty map"),
    new TestCaseData("fun f(a: Int): String = \"${mapOf(Int.MAX_VALUE to a, Int.MIN_VALUE to 2, 0 to 3).toSortedMap(compareByDescending { it })}\"", "{2147483647=1, 0=3, -2147483648=2}").SetArgDisplayNames("the extremes of Int"),
    new TestCaseData("fun g(m: Map<Int, Int>, d: Boolean): Map<Int, Int> {\n  var r: Map<Int, Int> = m.toSortedMap()\n  r += 5 to 5\n  if (d) return m.toSortedMap(compareByDescending { it })\n  return r\n}\n\nfun f(a: Int): String = \"${g(mapOf(2 to a, 1 to 2, 9 to 3), true)} ${g(mapOf(2 to a, 1 to 2), false)}\"", "{9=3, 2=1, 1=2} {1=2, 2=1, 5=5}").SetArgDisplayNames("when and a var of Map"),
    new TestCaseData("fun g(m: Map<Int, Int>): Map<Int, Int> = m.toSortedMap(compareByDescending { it })\n\nfun f(a: Int): String { val m = g(mapOf(2 to a, 7 to 2)); return \"$m ${g(m + (4 to 4))} ${m.toSortedMap()} ${m.toMap()}\" }", "{7=2, 2=1} {7=2, 4=4, 2=1} {2=1, 7=2} {7=2, 2=1}").SetArgDisplayNames("a copy of a sorted one"),
    new TestCaseData("open class A(val n: Int)\nclass B(n: Int) : A(n)\nfun g(m: Map<Int, B>): Map<Int, A> = m.toSortedMap()\n\nfun f(a: Int): String = g(mapOf(2 to B(a), 1 to B(5))).mapValues { (k, v) -> k * 10 + v.n }.toString()", "{1=15, 2=21}").SetArgDisplayNames("a wider value type"),
    new TestCaseData("object O {\n  private val m = mapOf(\"b\" to 1, \"a\" to 2)\n  val s: Map<String, Int> get() = m.toSortedMap()\n  val t: Map<String, Int> = m.toSortedMap(compareByDescending { it })\n}\n\nfun f(a: Int): String = \"${O.s} ${O.t} ${O.t[\"a\"]}\"", "{a=2, b=1} {b=1, a=2} 2").SetArgDisplayNames("a getter and an object"),
    new TestCaseData("fun f(a: Int): String { val w = mapOf(\"x\" to 3, \"y\" to a, \"z\" to 2); return \"${mapOf(\"x\" to 1, \"y\" to 2, \"z\" to 3).toSortedMap(compareBy { w[it] })}\" }", "{y=2, z=3, x=1}").SetArgDisplayNames("a selector from a variable"),
    new TestCaseData("class C(private val m: Map<Int, Int>) {\n  val s: Map<Int, Int>\n    get() {\n      if (m.size > 2) return m\n      return m.toSortedMap(compareByDescending { it })\n    }\n}\n\nfun f(a: Int): String = \"${C(mapOf(2 to a, 7 to 2)).s}\"", "{7=2, 2=1}").SetArgDisplayNames("a getter with a body"),
    new TestCaseData("var n = 0\nfun c(): Comparator<Int> { n++; return Comparator { x, y -> y - x } }\nfun g(m: Map<Int, Int>?): String = \"${m?.toSortedMap(c())} $n\"\n\nfun f(a: Int): String = g(null) + g(mapOf(1 to a, 2 to 2))", "null 0{2=2, 1=1} 1").SetArgDisplayNames("the comparator of a null map")
  ];

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [TestCaseSource(nameof(_snippets))]
  public void TheValue_IsKotlincs(string source, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [1])), Is.EqualTo(expected));

  [TestCaseSource(nameof(_snippets))]
  public void InCSharp_TheValueIsKotlincs(string source, string expected)
    => Assert.That(GeneratedCSharp.Compile(LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content, false).Method("f").Invoke(null, [1]), Is.EqualTo(expected));

  [TestCase("fun g(m: Map<String, Int>): Map<String, Int> = m.toSortedMap(compareBy { it.length })\n\nfun f(a: Int): String = \"${g(mapOf(\"b\" to a))}\"", "where a write could reach it")]
  [TestCase("fun g(m: Map<String, Int>): Map<String, Int> = m.toSortedMap(String.CASE_INSENSITIVE_ORDER)\n\nfun f(a: Int): String = \"${g(mapOf(\"b\" to a))}\"", "where a write could reach it")]
  [TestCase("fun g(m: Map<String, Int>) = m.toSortedMap()\n\nfun f(a: Int): String = \"${g(mapOf(\"b\" to a))}\"", "where a write could reach it")]
  [TestCase("fun g(m: Map<String, Int>): MutableMap<String, Int> = m.toSortedMap()\n\nfun f(a: Int): String = \"${g(mapOf(\"b\" to a))}\"", "where a write could reach it")]
  [TestCase("fun g(m: Map<String, Int>): java.util.SortedMap<String, Int> { return m.toSortedMap() }\n\nfun f(a: Int): String = \"${g(mapOf(\"b\" to a))}\"", "where a write could reach it")]
  [TestCase("fun f(a: Int): String { val m = mapOf(\"bb\" to a, \"a\" to 2); val s: MutableMap<String, Int> = m.toSortedMap(); return \"$s\" }", "where a write could reach it")]
  [TestCase("fun g(m: Map<String, Int>): Map<String, Int> {\n  listOf(1).forEach { return m.toSortedMap() }\n  return m\n}\n\nfun f(a: Int): String = \"${g(mapOf(\"b\" to a))}\"", "where a write could reach it")]
  [TestCase("class C(private val m: Map<String, Int>) {\n  val s: MutableMap<String, Int>\n    get() { return m.toSortedMap() }\n  val t: MutableMap<String, Int> get() = m.toSortedMap()\n}\n\nfun f(a: Int): String = \"${C(mapOf(\"b\" to a)).s}\"", "where a write could reach it")]
  [TestCase("fun f(a: Int): String { val m = mapOf(\"bb\" to a, \"a\" to 2); return listOf(1).map { return@map m.toSortedMap() }.toString() }", "where a write could reach it")]
  [TestCase("fun f(a: Int): String { val m = mapOf(\"bb\" to a, \"a\" to 2); val s = m.toSortedMap(compareBy { it.length }); return \"${s[\"b\"]}\" }", "a key looked up in")]
  [TestCase("fun f(a: Int): String { val m = mapOf(\"bb\" to a, \"a\" to 2); return \"${\"b\" in m.toSortedMap(compareBy { it.length })}\" }", "a key looked up in")]
  [TestCase("fun f(a: Int): String { val m = mapOf(\"bb\" to a, \"a\" to 2); return \"${m.toSortedMap(compareBy { it.length }) == m}\" }", "a key looked up in")]
  [TestCase("fun f(a: Int): String { val m = mapOf(\"bb\" to a, \"a\" to 2); return \"${m.toSortedMap(3)}\" }", "toSortedMap takes a Comparator of String here")]
  [TestCase("data class K(val n: Int)\n\nfun f(a: Int): String = \"${mapOf(K(a) to 1).toSortedMap(compareBy { it })}\"", "comparing K values is outside the imported subset")]
  public void OutsideTheSubset_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
