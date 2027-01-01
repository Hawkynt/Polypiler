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
/// <c>xs - x</c>, <c>xs - ys</c> and <c>ifEmpty { … }</c> of collections (#4782): a new collection without the first
/// element equal to <c>x</c>, or without every one in <c>ys</c>; the collection itself or the lambda's value, which is made only
/// where it is empty. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinCollectionMinusTests {

  /// <summary>The snippets, each with the arguments of <c>f</c> and what <c>kotlinc</c>'s code gives for them.</summary>
  private static readonly (string Source, (int Argument, string Expected)[] Calls)[] _snippets = [
    ("fun f(a: Int): String = \"\" + (listOf(1, 2, 1, 3) - a)", [(1, "[2, 1, 3]"), (9, "[1, 2, 1, 3]")]),
    ("fun f(a: Int): String = \"\" + (listOf(1, 2, 1, 3) - listOf(1, a))", [(3, "[2]"), (9, "[2, 3]")]),
    ("fun f(a: Int): String = \"\" + (listOf(a, 1, 2, a) - setOf(1, a))", [(5, "[2]")]),
    ("fun f(a: Int): String = \"\" + (listOf(a) - setOf<Int>())", [(5, "[5]")]),
    ("fun f(a: Int): String = \"\" + (setOf(3, 1, 2) - a)", [(1, "[3, 2]"), (9, "[3, 1, 2]")]),
    ("fun f(a: Int): String = \"\" + (setOf(3, 1, 2) - listOf(a, 2, 2))", [(3, "[1]"), (9, "[3, 1]")]),
    ("fun f(a: Int): String = \"\" + (setOf(\"a\", \"b1\") - setOf(\"b$a\"))", [(1, "[a]"), (2, "[a, b1]")]),
    ("fun f(a: Int): String = \"\" + (hashSetOf(10, 3, 7) - a)", [(3, "[10, 7]"), (1, "[10, 3, 7]")]),
    ("fun f(a: Int): String = \"\" + (listOf(\"x\", \"y\", \"x\") - \"x\" + \"z$a\")", [(1, "[y, x, z1]")]),
    ("data class T(val n: String, val k: Int)\nfun f(a: Int): String {\n  val all = List(4) { T(\"t$it\", it % 2) }\n  val odd = all.filter { it.k == a }\n  return \"${all - odd.toSet()} ${all - T(\"t2\", 0)}\"\n}", [(1, "[T(n=t0, k=0), T(n=t2, k=0)] [T(n=t0, k=0), T(n=t1, k=1), T(n=t3, k=1)]"), (7, "[T(n=t0, k=0), T(n=t1, k=1), T(n=t2, k=0), T(n=t3, k=1)] [T(n=t0, k=0), T(n=t1, k=1), T(n=t3, k=1)]")]),
    ("fun f(a: Int): String = \"\" + (listOf(0.0, -0.0, Double.NaN) - a * 0.0) + (listOf(0.0, -0.0, Double.NaN) - listOf(-0.0, Double.NaN))", [(1, "[-0.0, NaN][0.0]"), (-1, "[0.0, NaN][0.0]")]),
    ("fun f(a: Int): String {\n  val xs = mutableListOf(a, 5)\n  val ys = xs - 5\n  xs.add(9)\n  return \"$xs $ys ${xs - xs}\"\n}", [(3, "[3, 5, 9] [3] []")]),
    ("fun f(a: Int): String {\n  var xs = listOf(1, 2, 3)\n  xs = xs - a\n  return \"$xs\"\n}", [(2, "[1, 3]")]),
    ("fun f(a: Int): String = \"\" + List(a) { it }.ifEmpty { listOf(7, a) }", [(0, "[7, 0]"), (1, "[0]"), (2, "[0, 1]")]),
    ("fun f(a: Int): String = \"\" + List(a) { \"s$it\" }.ifEmpty { null }", [(0, "null"), (2, "[s0, s1]")]),
    ("fun f(a: Int): String = \"\" + (List(a) { it }.ifEmpty { null }?.size ?: -1)", [(0, "-1"), (2, "2")]),
    ("fun f(a: Int): String = \"\" + List(a) { it }.ifEmpty { emptyList() }.size", [(0, "0"), (2, "2")]),
    ("fun f(a: Int): String = \"\" + List(a) { it }.toSet().ifEmpty { setOf(4) }", [(0, "[4]"), (2, "[0, 1]")]),
    ("fun f(a: Int): String = \"\" + List(a) { it }.associate { it to \"v$it\" }.ifEmpty { mapOf(9 to \"n\") }", [(0, "{9=n}"), (2, "{0=v0, 1=v1}")]),
    ("fun f(a: Int): String {\n  var n = 0\n  val xs = List(a) { it }.ifEmpty { n++; listOf(5) }\n  return \"$xs $n\"\n}", [(0, "[5] 1"), (1, "[0] 0")]),
    ("fun f(a: Int): String {\n  val xs = MutableList(a) { it }\n  val ys = xs.ifEmpty { listOf(8) }\n  xs.add(9)\n  return \"$xs $ys\"\n}", [(0, "[9] [8]"), (1, "[0, 9] [0, 9]")]),
    ("fun f(a: Int): String {\n  val xs = List(a) { it }.ifEmpty { return \"none\" }\n  return \"$xs\"\n}", [(0, "none"), (1, "[0]")]),
    ("fun f(a: Int): String = try {\n  \"\" + List(a) { it }.ifEmpty { throw IllegalStateException(\"no $a\") }\n} catch (e: IllegalStateException) {\n  \"${e.message}\"\n}", [(0, "no 0"), (1, "[0]")]),
    ("fun g(a: Int): List<Int>? = if (a < 0) null else List(a) { it }\nfun f(a: Int): String = \"\" + g(a)?.ifEmpty { listOf(6) }", [(-1, "null"), (0, "[6]"), (1, "[0]")]),
    ("fun f(a: Int): String {\n  var n = a\n  return \"${n++} ${List(a) { it }.ifEmpty { listOf(n++) }} $n\"\n}", [(0, "0 [1] 2"), (1, "1 [0] 2")]),
    ("fun f(a: Int): String = \"\" + List(0) { it }.ifEmpty { if (a > 1) listOf(1) else listOf(2, a) }", [(1, "[2, 1]"), (2, "[1]")]),
    ("fun f(a: Int): String {\n  var s = \"\"\n  for (k in 0..4) {\n    val xs = List(k % 2) { k }.ifEmpty { if (k > a) break else continue }\n    s += \"$xs\"\n  }\n  return s\n}", [(1, "[1]"), (3, "[1][3]")]),
    ("fun h(a: Int): List<Int>? = if (a < 0) null else List(a) { it }\nfun f(a: Int): String = \"${h(a)?.ifEmpty { null } ?: listOf(77)} ${List(a + 1) { it }.ifEmpty { h(-1) }} ${List(a + 1) { it }.ifEmpty { h(1) }}\"", [(-1, "[77] null [0]"), (0, "[77] [0] [0]"), (1, "[0] [0, 1] [0, 1]")]),
    ("fun f(a: Int): String {\n  var n = a\n  fun next(): Int = n++\n  return \"${listOf(next(), 5, 6) - next() - setOf(next())} $n\"\n}", [(4, "[4] 7"), (5, "[5, 5] 8"), (0, "[0, 5, 6] 3")])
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

  [TestCase("fun f(a: Int): Int = (listOf(\"a\") - arrayOf(\"a\")).size", "PLY1640", "the operator '-' of")]
  [TestCase("fun f(a: Int): Int = (listOf(listOf(1)) - listOf(a)).size", "PLY1640", "the operator '-' of")]
  [TestCase("fun f(a: Int): Int = (setOf(listOf(1)) - setOf(a)).size", "PLY1640", "")]
  [TestCase("fun f(a: Int): String = \"\" + List(a) { it }.ifEmpty { \"x\" }", "PLY1620", "ifEmpty with a lambda of")]
  [TestCase("fun f(a: Int): String = \"\" + List(a) { it }.ifEmpty { listOf(\"x\") }", "PLY1620", "ifEmpty with a lambda of")]
  public void OutsideTheSubset_IsRefused(string source, string code, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(code).And.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
