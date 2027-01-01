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
/// <c>Comparator&lt;T&gt;</c> and the builders of <c>kotlin.comparisons</c> (#3191): classes and objects that
/// implement it, <c>compareBy</c>, <c>compareByDescending</c>, <c>thenBy</c>, <c>thenByDescending</c>,
/// <c>then</c>, <c>reversed</c>, <c>Comparator { … }</c>, <c>compareValues</c>, and <c>sortedWith</c>,
/// <c>minWithOrNull</c> and <c>maxWithOrNull</c>. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinComparatorsTests {

  private const string Prelude = """
    data class Item(val name: String, val year: Int?, val size: Long?)
    enum class Kind { POSTER, FANART, NFO }
    data class Side(val kind: Kind, val name: String)
    object Folded : Comparator<String> {
      override fun compare(a: String, b: String): Int = a.lowercase().compareTo(b.lowercase())
    }
    class ByLength : Comparator<String> {
      override fun compare(a: String, b: String): Int = a.length - b.length
    }
    fun items(): List<Item> = listOf(Item("b", 2000, 5L), Item("a", null, 7L), Item("c", 1990, null), Item("a", 2000, 1L), Item("d", 1990, 9L))
    fun names(list: List<Item>): String = list.joinToString(",") { it.name }
    fun words(): List<String> = listOf("bb", "B", "a", "ccc", "A", "", "b")
    fun by(descending: Boolean, value: (Item) -> Long?): Comparator<Item> {
      val present = compareBy<Item> { value(it) == null }
      val ordered = if (descending) present.thenByDescending(value) else present.thenBy(value)
      return ordered.then(compareBy { it.name })
    }
    val bestFirst: Comparator<Item> = compareByDescending<Item> { it.year ?: 0 }.thenByDescending { it.size ?: 0L }.thenBy { it.name }
    fun sizeOf(item: Item): Long? = item.size
    var log = ""
    fun e(n: Int): Int { log += "e$n;"; return n }
    fun g(): List<Int> { log += "g;"; return listOf(2, 3, 1) }
    class Down : Comparator<Int> { init { log += "down;" }; override fun compare(a: Int, b: Int): Int = b - a }
    fun down(l: List<Int>?): String = "${l?.sortedWith(Down())}"

    """;

  private static IrModule Import(string body) {
    var result = KotlinFrontend.Import("Snippet.kt", Prelude + "fun f(): String = " + body);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string body) => PrototypeFixture.InterpretedOutcome(Import(body), new PrototypeCall("f", []));

  // Null first and last; descending then ascending; a comparator of the keys; a function value as the selector; several selectors;
  // compare called; the greatest; a Comparator lambda; booleans; objects and classes that implement Comparator, reversed; strings by
  // their UTF-16 units; stability; only the sign; an exception; no calls for fewer than two; the first of equals; doubles; an array
  // and a set; enum keys; a property; a reference; compareValues by type; then.
  [TestCase("names(items().sortedWith(compareBy { it.year }))", "a,c,d,b,a")]
  [TestCase("names(items().sortedWith(compareByDescending<Item> { it.year }.thenBy { it.name }))", "a,b,c,d,a")]
  [TestCase("names(items().sortedWith(compareByDescending<Item> { it.size ?: 0L }.thenByDescending { it.name }))", "d,a,b,a,c")]
  [TestCase("names(items().sortedWith(compareBy(Folded) { it.name }))", "a,a,b,c,d")]
  [TestCase("names(items().sortedWith(compareBy<Item> { it.year }.thenBy(ByLength()) { it.name }))", "a,c,d,b,a")]
  [TestCase("names(items().sortedWith(by(true) { it.size }))", "d,a,b,a,c")]
  [TestCase("names(items().sortedWith(by(false) { it.size }))", "a,b,a,d,c")]
  [TestCase("names(items().sortedWith(compareBy<Item> { it.name }.reversed()))", "d,c,b,a,a")]
  [TestCase("items().sortedWith(compareBy({ it.name }, { it.year })).joinToString(\",\") { \"${it.name}${it.year}\" }", "anull,a2000,b2000,c1990,d1990")]
  [TestCase("\"${compareBy<Item> { it.year }.compare(items()[0], items()[1])}\"", "1")]
  [TestCase("\"${items().maxWithOrNull(compareBy { it.size ?: 0L })?.name}\"", "d")]
  [TestCase("names(items().sortedWith(Comparator { x, y -> y.name.compareTo(x.name) }))", "d,c,b,a,a")]
  [TestCase("names(items().sortedWith(compareBy { it.size }))", "c,a,b,a,d")]
  [TestCase("names(items().sortedWith(compareByDescending { it.size }))", "d,a,b,a,c")]
  [TestCase("items().sortedWith(compareBy<Item> { it.name }.thenByDescending { it.year }).joinToString(\",\") { \"${it.name}${it.year}\" }", "a2000,anull,b2000,c1990,d1990")]
  [TestCase("listOf(true, false, true, false).sortedWith(compareBy { it }).joinToString(\",\")", "false,false,true,true")]
  [TestCase("words().sortedWith(Folded).joinToString(\",\")", ",a,A,B,b,bb,ccc")]
  [TestCase("words().sortedWith(ByLength()).joinToString(\",\")", ",B,a,A,b,bb,ccc")]
  [TestCase("words().sortedWith(ByLength().reversed()).joinToString(\",\")", "ccc,bb,B,a,A,b,")]
  [TestCase("words().sortedWith(compareBy { it }).joinToString(\",\")", ",A,B,a,b,bb,ccc")]
  [TestCase("listOf(\"x\" to 2, \"y\" to 1, \"z\" to 2, \"w\" to 1, \"v\" to 2).sortedWith(compareByDescending { it.second }).joinToString(\",\") { it.first }", "x,z,v,y,w")]
  [TestCase("listOf(5, 1, 4).sortedWith(Comparator { a, b -> if (a < b) Int.MIN_VALUE else if (a > b) Int.MAX_VALUE else 0 }).joinToString(\",\")", "1,4,5")]
  [TestCase("try { listOf(2, 1).sortedWith(Comparator { _, _ -> throw IllegalStateException(\"cmp\") }); \"no\" } catch (e: IllegalStateException) { \"ise \" + e.message }", "ise cmp")]
  [TestCase("listOf(1).sortedWith(Comparator<Int> { _, _ -> throw IllegalStateException(\"never\") }).joinToString(\",\") + \"|\" + emptyList<Int>().sortedWith(Comparator { _, _ -> throw IllegalStateException(\"never\") }).joinToString(\",\")", "1|")]
  [TestCase("listOf(\"x\" to 2, \"y\" to 1, \"z\" to 2, \"w\" to 1).let { it.minWithOrNull(compareBy { p -> p.second })?.first + \" \" + it.maxWithOrNull(compareBy { p -> p.second })?.first }", "y x")]
  [TestCase("\"${emptyList<Int>().minWithOrNull(compareBy { it })} ${listOf(3, 7, 5).minWithOrNull(compareBy<Int> { kotlin.math.abs(it - 6) }.thenBy { it })}\"", "null 5")]
  [TestCase("listOf(1.0, Double.NaN, -0.0, 0.0, -1.0).sortedWith(compareBy { it }).joinToString(\",\") { if (it.isNaN()) \"NaN\" else if (it == 0.0) (if (1.0 / it < 0.0) \"-0\" else \"0\") else \"${it.toInt()}\" }", "-1,-0,0,1,NaN")]
  [TestCase("arrayOf(3, 1, 2).sortedWith(compareByDescending { it }).joinToString(\",\") + \"|\" + setOf(3, 1, 2).sortedWith(compareBy { -it }).joinToString(\",\")", "3,2,1|3,2,1")]
  [TestCase("listOf(Side(Kind.NFO, \"b\"), Side(Kind.POSTER, \"z\"), Side(Kind.NFO, \"a\"), Side(Kind.FANART, \"c\")).sortedWith(compareBy<Side> { it.kind }.thenBy(Folded) { it.name }).joinToString(\",\") { it.name }", "z,c,a,b")]
  [TestCase("names(items().sortedWith(bestFirst))", "b,a,d,c,a")]
  [TestCase("names(items().sortedWith(compareBy(::sizeOf)))", "c,a,b,a,d")]
  [TestCase("\"${compareBy<Item> { it.name }.reversed().compare(items()[0], items()[1])} ${compareByDescending<Item> { it.year }.compare(items()[1], items()[0])} ${Folded.compare(\"B\", \"a\")} ${ByLength().reversed().compare(\"ab\", \"c\")}\"", "-1 1 1 -1")]
  [TestCase("\"${compareValues(\"a\", \"e\")} ${compareValues(1.5, 1.5)} ${compareBy<Byte> { it }.compare(1, 5)} ${compareBy<Kind> { it }.compare(Kind.POSTER, Kind.NFO)} ${compareBy<Int?> { it }.compare(5, null)} ${compareBy<Boolean> { it }.compare(true, false)} ${compareBy<Long> { it }.compare(1L, 9L)}\"", "-4 0 -4 -2 1 1 -1")]
  [TestCase("names(items().sortedWith(compareBy<Item> { it.name }.then(compareByDescending { it.year })))", "a,a,b,c,d")]
  [TestCase("\"${listOf(3f, 1.5f, 2f).minWithOrNull(compareBy<Float> { kotlin.math.abs(it - 1f) - if (it > 1f) 0.5f else 0f })?.let { (it * 10f).toInt() }}\"", "15")]
  // Where the call stands in its expression, the receiver before the comparator; nullable elements; a safe call.
  [TestCase("\"${e(1)} ${g().sortedWith(compareBy { it })} ${g().maxWithOrNull(compareBy { it })} ${e(3)} $log\"", "1 [1, 2, 3] 3 3 e1;g;g;e3;")]
  [TestCase("\"${g().sortedWith(Down())} $log\"", "[3, 2, 1] g;down;")]
  [TestCase("\"${listOf<Int?>(3, null, 1).minWithOrNull(compareBy { it })} ${listOf<Int?>(3, null, 1).maxWithOrNull(compareBy { it })} ${listOf<Int?>().maxWithOrNull(compareBy { it })}\"", "null 3 null")]
  [TestCase("down(null) + down(g())", "null[3, 2, 1]")]
  // An object expression that is a Comparator: an argument, one that reads a variable of its function, a variable reversed and called, a property that reads the class around it.
  [TestCase("listOf(3, 1, 2).sortedWith(object : Comparator<Int> { override fun compare(a: Int, b: Int): Int = a - b }).toString()", "[1, 2, 3]")]
  [TestCase("signed(-1).toString()\nfun signed(sign: Int): Int? = listOf(1, 3, 2).maxWithOrNull(object : Comparator<Int> { override fun compare(a: Int, b: Int) = sign * (a - b) })", "1")]
  [TestCase("twice()\nfun twice(): String { val c = object : Comparator<String> { override fun compare(a: String, b: String): Int = b.length - a.length }; return \"${listOf(\"a\", \"ccc\", \"bb\").sortedWith(c)} ${listOf(\"a\", \"ccc\", \"bb\").sortedWith(c.reversed())} ${c.compare(\"a\", \"ccc\")}\" }", "[ccc, bb, a] [a, bb, ccc] 2")]
  [TestCase("listOf(19, 21, 5).sortedWith(Keyed().order).toString()\nclass Keyed { val order = object : Comparator<Int> { override fun compare(a: Int, b: Int) = key(a) - key(b) }; fun key(n: Int): Int = n % 10 }", "[21, 5, 19]")]
  public void TheComparator_OrdersAsKotlinDoes(string body, string expected)
    => Assert.That(Run(body), Is.EqualTo(expected));

  // The C# translation sorts the same: a delegate for the comparator, a helper for the sort.
  [TestCase("names(items().sortedWith(compareByDescending<Item> { it.year }.thenBy { it.name }))")]
  [TestCase("words().sortedWith(ByLength().reversed()).joinToString(\",\")")]
  [TestCase("names(items().sortedWith(by(true) { it.size }))")]
  [TestCase("\"${items().minWithOrNull(compareBy(Folded) { it.name })?.size}\"")]
  [TestCase("\"${e(1)} ${g().sortedWith(compareBy { it })} ${g().maxWithOrNull(compareBy { it })} ${e(3)} $log\"")]
  [TestCase("\"${g().sortedWith(Down())} $log\"")]
  [TestCase("\"${listOf<Int?>(3, null, 1).minWithOrNull(compareBy { it })} ${listOf<Int?>(3, null, 1).maxWithOrNull(compareBy { it })} ${listOf<Int?>().maxWithOrNull(compareBy { it })}\"")]
  public void TheCSharp_SortsTheSame(string body) {
    var module = Import(body);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Net100)[0].Content, false);
    Assert.That(compiled.Outcome(new PrototypeCall("f", [])), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", []))));
  }

  // What the subset refuses by name, and what has no faithful equivalent.
  [TestCase("listOf(1).sortedWith(naturalOrder()).size", "naturalOrder of kotlin.comparisons")]
  [TestCase("listOf(1).sortedWith(reverseOrder()).size", "reverseOrder of kotlin.comparisons")]
  [TestCase("listOf(1).sortedWith(nullsFirst(compareBy { it })).size", "nullsFirst of kotlin.comparisons")]
  [TestCase("listOf(1).sortedWith(compareBy<Int> { it }.thenComparator { a, b -> 0 }).size", "thenComparator of a Comparator")]
  [TestCase("mutableListOf(1).also { it.sortWith(compareBy { x -> x }) }.size", "sortWith with a Comparator")]
  [TestCase("listOf(\"a\").sortedWith(compareBy { it[0] }).size", "compareValues of a Char")]
  [TestCase("listOf(items()[0]).sortedWith(compareBy { it }).size", "comparing Item values")]
  [TestCase("charArrayOf('a').sortedWith(Comparator { a, b -> 0 }).size", "sortedWith of Char elements")]
  [TestCase("listOf(1).sortedWith(5).size", "sortedWith takes a Comparator of Int")]
  [TestCase("listOf(1).sortedWith(compareBy<String> { it }).size", "sortedWith takes a Comparator of Int")]
  [TestCase("listOf(\"a\").sortedWith(compareBy(Folded) { it.length }).size", "compares no Int values")]
  [TestCase("listOf(1).sortedWith(compareBy()).size", "compareBy with 0 arguments")]
  [TestCase("listOf(1).sortedWith(compareByDescending({ it }, { -it })).size", "compareByDescending takes one selector")]
  [TestCase("listOf(1).sortedWith(compareBy(selector = { it })).size", "compareBy with named or spread arguments")]
  [TestCase("listOf(1).sortedWith(compareBy<Int> { it }.thenBy(5)).size", "thenBy takes a lambda of one Int")]
  [TestCase("listOf(1).sortedWith(compareBy<Int> { it }.reversed(1)).size", "reversed of a Comparator with 1 arguments")]
  [TestCase("compareBy { it }.compare(1, 2)", "compareBy without its type argument")]
  public void TheRest_IsRefused(string body, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", Prelude + "fun f(): Int = " + body);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  // The declarations around Comparator the subset refuses.
  [TestCase("class C : Comparator<String>() { override fun compare(a: String, b: String): Int = 0 }", "the interface 'Comparator' has no constructor to call")]
  [TestCase("interface C : Comparator<String>", "extending Comparator is outside the imported subset")]
  [TestCase("val c: Comparator = compareBy<Int> { it }", "Comparator takes the type of the elements it compares")]
  [TestCase("abstract class C : Comparator<String>\nfun g(c: C): Int = listOf(\"a\").sortedWith(c).size", "implements Comparator without a compare of its own")]
  public void TheDeclarations_AreRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
