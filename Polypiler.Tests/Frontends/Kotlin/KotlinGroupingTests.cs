using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>groupBy</c> and <c>associateBy</c> with a key and with a transform (#4): a map in the order of its first keys, the key of
/// an element made before its value. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinGroupingTests {

  /// <summary>The snippets, each with the arguments of <c>f</c> and what <c>kotlinc</c>'s code gives for them.</summary>
  private static readonly (string Source, (int Argument, string Expected)[] Calls)[] _snippets = [
    ("fun f(a: Int): String = \"\" + listOf(1, 2, 3, 4, 5).groupBy { it % a }", [(1, "{0=[1, 2, 3, 4, 5]}"), (2, "{1=[1, 3, 5], 0=[2, 4]}"), (3, "{1=[1, 4], 2=[2, 5], 0=[3]}")]),
    ("fun f(a: Int): String = \"\" + List(a) { it }.groupBy { it % 2 }", [(0, "{}"), (1, "{0=[0]}"), (3, "{0=[0, 2], 1=[1]}")]),
    ("fun f(a: Int): String = \"\" + listOf(\"Bb\", \"a\", \"bB\", \"A\", \"c$a\").groupBy { it.lowercase() }", [(1, "{bb=[Bb, bB], a=[a, A], c1=[c1]}")]),
    ("data class T3(val n: String, val k: Int)\nfun f(a: Int): String {\n  val all = List(4) { T3(\"t$it\", it % a) }\n  return all.groupBy { it.k }.map { (k, g) -> \"$k:${g.size}${g.first().n}\" }.joinToString()\n}", [(1, "0:4t0"), (2, "0:2t0, 1:2t1")]),
    ("data class T4(val n: String, val k: Int)\nfun f(a: Int): String = \"\" + listOf(T4(\"x\", 1), T4(\"y\", a), T4(\"x\", 1)).groupBy { it.n to it.k }.values.map { it.size }", [(1, "[2, 1]"), (2, "[2, 1]")]),
    ("data class T5(val n: String, val k: Int)\nfun f(a: Int): String = \"\" + listOf(T5(\"x\", 1), T5(\"y\", a), T5(\"x\", 2)).groupBy({ it.n }, { it.k })", [(1, "{x=[1, 2], y=[1]}"), (2, "{x=[1, 2], y=[2]}")]),
    ("data class T6(val n: String, val k: Int)\nfun f(a: Int): String = \"\" + listOf(T6(\"x\", 1), T6(\"y\", a)).groupBy({ it.n }) { it.k * 2 }", [(3, "{x=[2], y=[6]}")]),
    ("fun odd7(x: Int): Boolean = x % 2 == 1\nfun twice7(x: Int): Int = x * 2\nfun f(a: Int): String = \"\" + listOf(1, 2, a).groupBy(::odd7) + listOf(1, 2, a).groupBy(::odd7, ::twice7)", [(3, "{true=[1, 3], false=[2]}{true=[2, 6], false=[4]}"), (4, "{true=[1], false=[2, 4]}{true=[2], false=[4, 8]}")]),
    ("fun f(a: Int): String {\n  var s = \"\"\n  val m = listOf(3, 1, a).groupBy({ s += \"k$it\"; it % 2 }, { s += \"v$it\"; -it })\n  return \"$s $m\"\n}", [(2, "k3v3k1v1k2v2 {1=[-3, -1], 0=[-2]}"), (5, "k3v3k1v1k5v5 {1=[-3, -1, -5]}")]),
    ("fun f(a: Int): String {\n  val m = listOf(1, 2, 3).groupBy { if (it == a) return \"left $it\" else it > 1 }\n  return \"$m\"\n}", [(2, "left 2"), (9, "{false=[1], true=[2, 3]}")]),
    ("fun f(a: Int): String = \"\" + listOf(1, 2, 3, 4).groupBy { if (it == a) return@groupBy \"own\"\n  if (it > 2) \"high\" else \"low\" }", [(2, "{low=[1], own=[2], high=[3, 4]}"), (9, "{low=[1, 2], high=[3, 4]}")]),
    ("fun f(a: Int): String = try {\n  \"\" + listOf(1, 0, a).groupBy { 6 / it }\n} catch (e: ArithmeticException) {\n  \"thrown\"\n}", [(1, "thrown")]),
    ("fun f(a: Int): String = \"\" + setOf(5, 3, a, 8).groupBy { it > 4 }", [(3, "{true=[5, 8], false=[3]}"), (9, "{true=[5, 9, 8], false=[3]}")]),
    ("fun f(a: Int): String = \"\" + hashSetOf(20, 3, a).groupBy { it % 2 == 0 }", [(7, "{false=[3, 7], true=[20]}"), (16, "{true=[16, 20], false=[3]}")]),
    ("fun f(a: Int): String = \"\" + intArrayOf(4, a, 6).groupBy { it / 5 } + (1..a).groupBy { it % 3 }", [(0, "{0=[4, 0], 1=[6]}{}"), (5, "{0=[4], 1=[5, 6]}{1=[1, 4], 2=[2, 5], 0=[3]}")]),
    ("fun f(a: Int): String = \"\" + \"banana$a\".groupBy({ it == 'a' }, { it.code })", [(1, "{false=[98, 110, 110, 49], true=[97, 97, 97]}")]),
    ("fun g16(a: Int): List<Int>? = if (a < 0) null else List(a) { it }\nfun f(a: Int): String = \"\" + g16(a)?.groupBy { it % 2 } + (g16(a)?.groupBy { it % 2 }?.size ?: -1)", [(-1, "null-1"), (0, "{}0"), (3, "{0=[0, 2], 1=[1]}2")]),
    ("fun f(a: Int): String {\n  val m = listOf(1, 2, 3, 4).groupBy { it % 2 }\n  val xs = mutableListOf(a)\n  val n = xs.groupBy { it }\n  xs.add(7)\n  return \"${m[0]} ${m[a]} ${m.keys.toList()} $n ${m.containsKey(a)}\"\n}", [(1, "[2, 4] [1, 3] [1, 0] {1=[1]} true"), (5, "[2, 4] null [1, 0] {5=[5]} false")]),
    ("fun by18(xs: List<Int>, a: Int): Map<Int, List<Int>> = xs.groupBy { it / 10 * 10 }\nfun f(a: Int): String {\n  var s = \"\"\n  for ((k, v) in by18(listOf(a, 12, 25, 18), a)) s += \"$k=$v;\"\n  return s\n}", [(3, "0=[3];10=[12, 18];20=[25];"), (21, "20=[21, 25];10=[12, 18];")]),
    ("fun f(a: Int): String {\n  var s = \"\"\n  listOf(\"x\", \"yy\", \"z\").groupBy { it.length }.forEach { (n, g) -> g.groupBy { it == \"z\" }.forEach { (b, h) -> s += \"$n$b$h$a \" } }\n  return s\n}", [(1, "1false[x]1 1true[z]1 2false[yy]1 ")]),
    ("fun f(a: Int): String {\n  var n = a\n  return \"${n++} ${listOf(1, 2).groupBy { n++ }} $n\"\n}", [(4, "4 {5=[1], 6=[2]} 7")]),
    ("class Box21(val xs: List<Int>) {\n  private val by = xs.groupBy { it % 3 }\n  fun of(k: Int): List<Int> = by[k] ?: emptyList()\n}\nfun f(a: Int): String { val b = Box21(listOf(1, 4, 5)); return \"${b.of(a)}\" }", [(0, "[]"), (1, "[1, 4]"), (2, "[5]")]),
    ("fun f(a: Int): String = \"\" + listOf(\"aa\", \"b\", \"cc\", \"d$a\").associateBy { it.length }", [(1, "{2=d1, 1=b}"), (11, "{2=cc, 1=b, 3=d11}")]),
    ("fun f(a: Int): String = \"\" + listOf(1, 2, 3, a).associateBy({ it % 2 }, { it * 10 }) + listOf(1, a).associateBy({ it }) { \"v$it\" }", [(1, "{1=10, 0=20}{1=v1}"), (8, "{1=30, 0=80}{1=v1, 8=v8}")]),
    ("fun f(a: Int): String {\n  var s = \"\"\n  val m = listOf(3, a, 5).associateBy({ s += \"k$it\"; it % 2 }, { s += \"v$it\"; it })\n  return \"$s $m\"\n}", [(2, "k3v3k2v2k5v5 {1=5, 0=2}"), (5, "k3v3k5v5k5v5 {1=5}")]),
    ("fun f(a: Int): String = \"\" + List(a) { it }.associateBy { it } + setOf(4, a).associateBy { \"k$it\" }", [(0, "{}{k4=4, k0=0}"), (2, "{0=0, 1=1}{k4=4, k2=2}")]),
    ("data class T26(val n: String, val k: Int)\nfun f(a: Int): String {\n  val m = listOf(T26(\"x\", 1), T26(\"y\", a), T26(\"x\", 3)).associateBy { it.n }\n  return \"${m[\"x\"]?.k} ${m[\"y\"]?.k} ${m[\"z\"]?.k} ${m.size}\"\n}", [(7, "3 7 null 2")]),
    ("data class T27(val n: String, val k: Int)\nfun f(a: Int): String = \"\" + listOf(T27(\"x\", 1), T27(\"y\", a), T27(\"x\", 3)).distinctBy { it.n }.map { it.k } + listOf(3, a, 5, 3).distinctBy { it % 2 }", [(1, "[1, 1][3]"), (4, "[1, 4][3, 4]")]),
    ("fun f(a: Int): String {\n  var s = \"\"\n  val xs = List(a) { it }.distinctBy { s += \"k$it\"; it / 2 }\n  return \"$s $xs ${xs.any()} ${xs.none()} ${xs.toSet().any()} ${mapOf(1 to 2).none()}\"\n}", [(0, " [] false true false false"), (1, "k0 [0] true false true false"), (5, "k0k1k2k3k4 [0, 2, 4] true false true false")]),
    ("fun g29(a: Int): List<String>? = if (a < 0) null else listOf(\"a\", \"B\", \"b$a\", \"A\")\nfun f(a: Int): String = \"\" + g29(a)?.distinctBy { it.lowercase() } + g29(a)?.distinctBy { it.length } + intArrayOf(a, 4, a).distinctBy { it }", [(-1, "nullnull[-1, 4]"), (2, "[a, B, b2][a, b2][2, 4]")]),
    ("fun f(a: Int): String = \"\" + charArrayOf('a', 'b', 'a').groupBy({ it == 'a' }, { it.code + a })", [(1, "{true=[98, 98], false=[99]}")]),
    ("fun f(a: Int): String = \"\" + mapOf(1 to \"x\", a to \"y\").map { it.key * 2 } + mapOf(1 to \"x\", a to \"y\").map { (k, v) -> \"$v$k\" }", [(1, "[2][y1]"), (4, "[2, 8][x1, y4]")]),
    ("fun f(a: Int): String {\n  var s = \"\"\n  mapOf(3 to 4, a to 5).forEach { (k, v) -> if (k == 7) return@forEach\n    s += \"$k$v \" }\n  return s\n}", [(1, "34 15 "), (7, "34 ")]),
    ("fun f(a: Int): String {\n  mapOf(3 to 4, a to 5).forEach { if (it.value == 5) return \"at ${it.key}\" }\n  return \"none\"\n}", [(1, "at 1"), (3, "at 3")]),
    ("fun m34(a: Int): Map<Int, Int>? = if (a < 0) null else mapOf(a to a + 1)\nfun f(a: Int): String {\n  var n = 0\n  m34(a)?.forEach { (k, v) -> n += k * v } ?: n--\n  return \"$n ${m34(a)?.map { it.value }}\"\n}", [(-1, "-1 null"), (3, "12 [4]")]),
    ("fun f(a: Int): String = \"\" + mutableMapOf<Int, Int>().map { it.key + a } + hashMapOf(20 to 1, 3 to 2, a to 3).map { it.key }", [(5, "[][3, 20, 5]"), (16, "[][16, 3, 20]")])
  ];

  private static IEnumerable<TestCaseData> Calls()
    => _snippets.SelectMany((snippet, index) => snippet.Calls.Select(call => new TestCaseData(snippet.Source, call.Argument, call.Expected).SetArgDisplayNames($"{index}", $"{call.Argument}")));

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [TestCaseSource(nameof(Calls))]
  public void TheValue_IsKotlincs(string source, int argument, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [argument])), Is.EqualTo(expected));

  /// <summary>Every snippet in one module, its <c>f</c> numbered, as compiled C#.</summary>
  [Test]
  public void InCSharp_TheValuesAreKotlincs() {
    var source = string.Join("\n", _snippets.Select((snippet, index) => snippet.Source.Replace("fun f(", $"fun f{index}(", StringComparison.Ordinal)));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content, false);
    Assert.Multiple(() => {
      foreach (var (snippet, index) in _snippets.Select((snippet, index) => (snippet, index)))
        foreach (var (argument, expected) in snippet.Calls)
          Assert.That(compiled.Method($"f{index}").Invoke(null, [argument]), Is.EqualTo(expected), $"{snippet.Source} of {argument}");
    });
  }

  [TestCase("fun f(a: Int): Int = mapOf(1 to a).groupBy { it.key }.size", "PLY1630", "a function of the library with a lambda on")]
  [TestCase("fun f(a: Int): Int = \"ab$a\".groupBy { it.code }.size", "PLY1640", "a collection of Char")]
  [TestCase("fun f(a: Int): Int = mapOf(1 to \"x$a\").map { it.value[0] }.size", "PLY1640", "a collection of Char")]
  [TestCase("fun f(a: Int): Int = charArrayOf('a', 'b').associateBy { a }.size", "PLY1640", "a collection of Char")]
  [TestCase("fun f(a: Int): Int = charArrayOf('a', 'b').distinctBy { it.code }.size", "PLY1640", "a collection of Char")]
  [TestCase("fun f(a: Int): Int = listOf(\"ab\", \"c$a\").distinctBy { it[0] }.size", "PLY1640", "a collection of Char")]
  [TestCase("fun f(a: Int): Int = \"ab$a\".associateBy { it.code }.size", "PLY1640", "a collection of Char")]
  [TestCase("fun f(a: Int): Int = listOf(\"ab\", \"c$a\").groupBy { it[0] }.size", "PLY1640", "a collection of Char")]
  [TestCase("fun f(a: Int): Int = listOf(\"ab\", \"c$a\").associateBy({ it }, { it[0] }).size", "PLY1640", "a collection of Char")]
  [TestCase("fun f(a: Int): Int = listOf(1, a).groupBy { it * 1.5 }.size", "PLY1640", "of keys of the type")]
  [TestCase("fun f(a: Int): Int { val k = { x: Int -> x }; return listOf(1, a).groupBy(k, { it }).size }", "PLY1620", "the member 'groupBy'")]
  public void OutsideTheSubset_IsRefused(string source, string code, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(code).And.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
