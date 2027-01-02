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
/// Chains from <c>lineSequence()</c> of a string and <c>asSequence()</c> of a list or a set (#4783), and the steps
/// <c>mapNotNull</c> and the end <c>associate</c> of every chain: one loop that runs the lambdas in the lazy order of the
/// sequence. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinElementSequencesTests {

  /// <summary>The snippets, each with the arguments of <c>f</c> and what <c>kotlinc</c>'s code gives for them.</summary>
  private static readonly (string Source, (int Argument, string Expected)[] Calls)[] _snippets = [
    ("fun f(a: Int): String = \"\" + \"x\\r\\ny\\n\\rz$a\\n\".lineSequence().map { \"<$it>\" }.toList()", [(1, "[<x>, <y>, <>, <z1>, <>]")]),
    ("fun f(a: Int): String = \"\" + \"\".lineSequence().map { it.length + a }.toList()", [(1, "[1]")]),
    ("fun f(a: Int): String = \"\" + \"# c\\na\\t1\\n\\nb\\t$a\\na\\t3\".lineSequence().filter { it.isNotBlank() && !it.startsWith(\"#\") }.associate { it.substringBefore('\\t') to it.substringAfter('\\t') }", [(2, "{a=3, b=2}")]),
    ("fun f(a: Int): String = \"\" + \"1\\nx\\n3\".lineSequence().mapNotNull { it.toIntOrNull() }.filter { it > a }.toList()", [(0, "[1, 3]"), (1, "[3]"), (3, "[]")]),
    ("fun f(a: Int): String = \"\" + \"1 2\\nx\\n3 4\".lineSequence().mapNotNull { line ->\n  val p = line.split(\" \")\n  if (p.size < 2) return@mapNotNull null\n  val n = p[a].toIntOrNull() ?: return@mapNotNull null\n  n * 10\n}.toList()", [(0, "[10, 30]"), (1, "[20, 40]")]),
    ("fun f(a: Int): String = \"\" + \"\\n ;c\\n k$a \".lineSequence().map { it.trim() }.firstOrNull { it.isNotEmpty() && !it.startsWith(\";\") }", [(1, "k1")]),
    ("fun f(a: Int): String = \"\" + \"a\\nb\".lineSequence().firstOrNull { it.length > a }", [(0, "a"), (1, "null")]),
    ("fun f(a: Int): String = try {\n  \"a\\nb\".lineSequence().first { it.length > a }\n} catch (e: NoSuchElementException) {\n  \"${e.message}\"\n}", [(0, "a"), (1, "Sequence contains no element matching the predicate.")]),
    ("fun f(a: Int): String {\n  var log = \"\"\n  val r = listOf(1, 2, 3, 4).asSequence().map { log += \"m$it\"; it * a }.filter { log += \"f$it\"; it > 2 }.first()\n  return \"$r $log\"\n}", [(1, "3 m1f1m2f2m3f3"), (2, "4 m1f2m2f4")]),
    ("fun f(a: Int): String {\n  var log = \"\"\n  val r = listOf(1, 2, 3, 4).asSequence().takeWhile { log += \"t$it\"; it < a }.map { log += \"m$it\"; \"v$it\" }.toList()\n  return \"$r $log\"\n}", [(3, "[v1, v2] t1m1t2m2t3"), (1, "[] t1")]),
    ("fun f(a: Int): String = \"\" + setOf(3, a, 3).asSequence().filterNot { it == 1 }.toList()", [(1, "[3]"), (2, "[3, 2]")]),
    ("fun f(a: Int): String = \"\" + List(a) { it }.asSequence().firstOrNull()", [(0, "null"), (2, "0")]),
    ("fun f(a: Int): String = \"\" + listOf(\"p\", \"q\").asSequence().map { it to a }.associate { it }", [(4, "{p=4, q=4}")]),
    ("fun f(a: Int): String = \"\" + generateSequence(1) { if (it < 6) it + 1 else null }.mapNotNull { if (it % 2 == a) it * 2 else null }.toList()", [(0, "[4, 8, 12]"), (1, "[2, 6, 10]")]),
    ("fun f(a: Int): String = \"\" + generateSequence(a) { if (it < 3) it + 1 else null }.associate { it to it * it }", [(1, "{1=1, 2=4, 3=9}")]),
    ("fun f(a: Int): String = \"\" + listOf<Int?>(7, null, a).asSequence().mapNotNull { it }.map { it + 1 }.toList()", [(1, "[8, 2]")]),
    ("fun f(a: Int): String = \"\" + hashSetOf(10, 3, 7).asSequence().map { it + a }.toList()", [(1, "[11, 4, 8]")]),
    ("fun f(a: Int): String {\n  var n = a\n  fun text(): String { n++; return \"p$n\\nq\" }\n  return \"$n ${text().lineSequence().map { n *= 2; it + n }.toList()} $n\"\n}", [(1, "1 [p24, q8] 8")]),
    ("fun f(a: Int): String {\n  var xs = listOf(1, 2, 3)\n  val r = xs.asSequence().map { xs = listOf(it + a); it * xs[0] }.toList()\n  return \"$r $xs\"\n}", [(1, "[2, 6, 12] [4]")]),
    ("fun f(a: Int): String = List(3) { \"$it\\n${it + a}\".lineSequence().mapNotNull { s -> s.toIntOrNull()?.takeIf { it > 1 } }.firstOrNull().toString() }.toString()", [(1, "[null, 2, 2]"), (5, "[5, 6, 2]")]),
    ("fun f(a: Int): String = \"\" + \"ab\\ncd\".lineSequence().map { it[a] }.filter { it > 'a' }.associate { \"$it\" to it.code }", [(0, "{c=99}"), (1, "{b=98, d=100}")]),
    ("fun f(a: Int): String = \"\" + listOf<Int?>(7, null, a).asSequence().map { it }.filter { it != a }.toList()", [(1, "[7, null]")]),
    ("fun f(a: Int): String = \"\" + \"ab\\n\\ncd\".lineSequence().mapNotNull { if (it.isEmpty()) null else it[0] }.associate { \"$it\" to a }", [(1, "{a=1, c=1}")]),
    ("fun f(a: Int): String = \"\" + listOf(1, 2).asSequence().mapNotNull { it * a }.toList()", [(3, "[3, 6]")])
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

  [TestCase("fun f(a: Int): Int {\n  val s = \"a\".lineSequence()\n  return a\n}", "PLY1620", "'lineSequence'")]
  [TestCase("fun f(a: Int): Int {\n  val s = listOf(a).asSequence()\n  return a\n}", "PLY1620", "'asSequence'")]
  [TestCase("fun f(a: Int): String = \"\" + listOf(a).asSequence().sortedBy { it }.toList()", "PLY1620", "'asSequence'")]
  [TestCase("fun f(a: Int): String = \"\" + mapOf(a to 1).asSequence().toList()", "PLY1620", "'asSequence'")]
  [TestCase("fun f(a: Int): String = \"\" + \"ab\".asSequence().toList()", "PLY1620", "'asSequence'")]
  [TestCase("fun f(a: Int): Int? = \"a\".lineSequence()?.map { it.length }?.first()", "PLY1620", "'lineSequence'")]
  [TestCase("fun f(a: Int): Int? = \"a\".lineSequence().map { it.length }?.first()", "PLY1630", "?.first of a sequence")]
  [TestCase("fun f(a: Int): String = \"\" + \"ab\".lineSequence().map { it[0] }.toList()", "PLY1640", "Char")]
  [TestCase("fun f(a: Int): String = \"\" + \"ab\".lineSequence().map { it[0] }.first()", "PLY1640", "Char")]
  [TestCase("fun f(a: Int): String = \"\" + generateSequence(1) { it + 1 }.map { 'a' + it }.first()", "PLY1640", "Char")]
  [TestCase("fun f(a: Int): String = \"\" + listOf(a).asSequence().associate { it }", "PLY1630", "associate of a lambda that gives")]
  [TestCase("fun f(a: Int): String = \"\" + listOf(a).asSequence().associate()", "PLY1620", "'asSequence'")]
  [TestCase("fun f(a: Int): String = \"\" + listOf(a).asSequence().map { it.toString().toIntOrNull() }.firstOrNull()", "PLY1640", "nullable")]
  public void OutsideTheSubset_IsRefused(string source, string code, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(code).And.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  /// <summary>An extension of the program named as the library's function is the program's.</summary>
  [Test]
  public void AnExtensionOfTheProgram_IsCalled()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import("fun List<Int>.asSequence(): List<Int> = this + 5\nfun f(a: Int): String = \"\" + listOf(a).asSequence().map { it + 1 }.toList()"), new PrototypeCall("f", [1])), Is.EqualTo("[2, 6]"));

}
