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
/// The natural order of lists and sets (#3291): <c>sorted</c>, <c>sortedDescending</c>, <c>sort</c>,
/// <c>sortDescending</c>, <c>max</c>, <c>min</c>, <c>maxOrNull</c> and <c>minOrNull</c> of numbers, strings,
/// booleans and enum entries. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinNaturalOrdersTests {

  private const string Prelude = """
    enum class Kind { POSTER, FANART, NFO }
    data class P(val x: Int)
    var log = ""
    fun e(n: Int): Int { log += "e$n;"; return n }
    fun g(): List<Int> { log += "g;"; return listOf(2, 3, 1) }
    fun t(d: Double): String = if (d.isNaN()) "NaN" else if (d == 0.0) (if (1.0 / d < 0.0) "-0" else "0") else "${d.toInt()}"
    fun ds(): List<Double> = listOf(1.0, Double.NaN, -0.0, 0.0, -1.0, 0.0)

    """;

  private static IrModule Import(string body) {
    var result = KotlinFrontend.Import("Snippet.kt", Prelude + "fun f(): String = " + body);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // Doubles in the total order, the extremes as Math.max and Math.min; floats; strings by code unit; longs, ints and unsigned;
  // empty lists; sort in place; booleans; enums; a set; MediaDroyd's shapes.
  [TestCase("ds().sorted().joinToString(\",\") { t(it) }", "-1,-0,0,0,1,NaN")]
  [TestCase("ds().sortedDescending().joinToString(\",\") { t(it) }", "NaN,1,0,0,-0,-1")]
  [TestCase("\"${t(ds().max())} ${t(ds().min())} ${t(ds().maxOrNull()!!)} ${t(ds().minOrNull()!!)}\"", "NaN NaN NaN NaN")]
  [TestCase("\"${t(listOf(0.0, -0.0).max())} ${t(listOf(-0.0, 0.0).max())} ${t(listOf(0.0, -0.0).min())} ${t(listOf(-0.0, 0.0).min())}\"", "0 0 -0 -0")]
  [TestCase("\"${t(listOf(1.0, Double.NaN).max())} ${t(listOf(Double.NaN, 1.0).min())} ${t(listOf(1.0, Double.NaN).minOrNull()!!)} ${t(listOf(2.0, -1.0, 3.0).min())}\"", "NaN NaN NaN -1")]
  [TestCase("listOf(1f, Float.NaN, -0f, 0f).sorted().joinToString(\",\") { t(it.toDouble()) } + \" \" + t(listOf(1f, Float.NaN).max().toDouble()) + \" \" + t(listOf(1f, Float.NaN).minOrNull()!!.toDouble())", "-0,0,1,NaN NaN NaN")]
  [TestCase("listOf(\"b\", \"B\", \"\\u00e9\", \"a\", \"\\uffff\", \"\\ud83d\\ude00\", \"aa\", \"Z\", \"\").sorted().joinToString(\"|\") { s -> s.map { c -> \"${c.code}\" }.joinToString(\"+\") }", "|66|90|97|97+97|98|233|55357+56832|65535")]
  [TestCase("listOf(\"b\", \"a\", \"c\").sortedDescending().joinToString(\",\") + \" \" + listOf(\"b\", \"a\", \"c\").max() + \" \" + listOf(\"b\", \"a\").minOrNull()", "c,b,a c a")]
  [TestCase("listOf(3L, -1L, 2L).sorted().joinToString(\",\") + \" \" + listOf(3, 1, 2).sortedDescending().joinToString(\",\") + \" \" + listOf(3, 1, 2).max() + \" \" + emptyList<Int>().maxOrNull()", "-1,2,3 3,2,1 3 null")]
  [TestCase("listOf(3u, 1u, 4000000000u).sorted().joinToString(\",\") + \" \" + listOf(3u, 4000000000u).max()", "1,3,4000000000 4000000000")]
  [TestCase("mutableListOf(3, 1, 2).also { it.sort() }.joinToString(\",\") + \" \" + mutableListOf(3.0, Double.NaN, -0.0, 0.0).also { it.sort() }.joinToString(\",\") { t(it) }", "1,2,3 -0,0,3,NaN")]
  [TestCase("listOf(true, false, true).sorted().joinToString(\",\") + \" \" + listOf(true, false).max() + \" \" + listOf(false, true).minOrNull()", "false,true,true true false")]
  [TestCase("listOf(Kind.NFO, Kind.POSTER, Kind.FANART).sorted().joinToString(\",\") + \" \" + listOf(Kind.POSTER, Kind.NFO).maxOrNull() + \" \" + mutableListOf(Kind.POSTER, Kind.NFO, Kind.FANART).also { it.sortDescending() }.joinToString(\",\")", "POSTER,FANART,NFO NFO NFO,FANART,POSTER")]
  [TestCase("setOf(3, 1, 2).sorted().joinToString(\",\") + \" \" + setOf(3, 1, 2).max() + \" \" + setOf(3, 1, 2).sortedDescending().joinToString(\",\")", "1,2,3 3 3,2,1")]
  [TestCase("\"${listOf(5L, 1L, 9L).filter { it > 2 }.minOrNull()} ${listOf<Int>().maxOrNull() ?: 0} ${t((listOf(1.5f, Float.NaN).maxOrNull() ?: 0f).toDouble())}\"", "5 0 NaN")]
  [TestCase("listOf(1).sorted().joinToString(\",\") + \"|\" + emptyList<Long>().sorted().joinToString(\",\") + \"|\" + listOf(7).min()", "1||7")]
  [TestCase("try { emptyList<Int>().max(); \"no\" } catch (e: NoSuchElementException) { \"nse\" }", "nse")]
  [TestCase("try { emptyList<String>().min(); \"no\" } catch (e: NoSuchElementException) { \"nse\" }", "nse")]
  // Where the call stands in its expression, not before it; the integers the IR compares only widened.
  [TestCase("\"${e(1)} ${g().sorted()} ${e(3)} $log\"", "1 [1, 2, 3] 3 e1;g;e3;")]
  [TestCase("\"${listOf(5.toByte(), (-1).toByte()).sorted()} ${listOf(300.toShort(), (-300).toShort()).sortedDescending()} ${listOf(5, -1, 200).sortedBy { it.toByte() }} ${setOf((-3).toByte(), 7.toByte()).max()}\"", "[-1, 5] [300, -300] [200, -1, 5] 7")]
  [TestCase("\"${e(1)} ${g().maxOrNull()} ${g().min()} $log\"", "1 3 1 e1;g;g;")]
  public void TheNaturalOrder_IsKotlins(string body, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(body), new PrototypeCall("f", [])), Is.EqualTo(expected));

  // The C# translation gives the same.
  [TestCase("ds().sorted().joinToString(\",\") { t(it) }")]
  [TestCase("\"${t(listOf(1.0, Double.NaN).max())} ${t(listOf(-0.0, 0.0).min())} ${listOf(\"b\", \"B\", \"a\").sorted()} ${listOf(3L, 1L).minOrNull()}\"")]
  [TestCase("\"${e(1)} ${g().sorted()} ${e(3)} $log\"")]
  [TestCase("\"${listOf(5.toByte(), (-1).toByte()).sorted()} ${listOf(300.toShort(), (-300).toShort()).sortedDescending()} ${listOf(5, -1, 200).sortedBy { it.toByte() }} ${setOf((-3).toByte(), 7.toByte()).max()}\"")]
  public void TheCSharp_GivesTheSame(string body) {
    var module = Import(body);
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Net100)[0].Content, false);
    Assert.That(compiled.Outcome(new PrototypeCall("f", [])), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", []))));
  }

  // Elements of a class have no natural order in the subset.
  [TestCase("listOf(P(1)).sorted().size")]
  [TestCase("listOf(P(1)).maxOrNull()!!.x")]
  public void ElementsOfAClass_AreRefused(string body) {
    var result = KotlinFrontend.Import("Snippet.kt", Prelude + "fun f(): Int = " + body);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("the subset has the natural order of numbers, strings, booleans and enum entries"), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
