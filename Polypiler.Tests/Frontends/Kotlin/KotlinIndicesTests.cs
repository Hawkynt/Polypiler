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
/// <c>indices</c> of a list, a set, a string and an array as an <c>IntRange</c> value (#3394), and the functions of a
/// progression it is read with - <c>reversed()</c>, <c>toList()</c>, <c>count()</c>, <c>contains(x)</c>: what a snippet
/// computes in the interpreter, with what <c>kotlinc</c> 2.4.21 on JDK 27 printed for the same call; the C#; and what
/// is refused.
/// </summary>
[TestFixture]
public sealed class KotlinIndicesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  private const string Filtered = "fun f(a: Int): Int { val xs = listOf(5, -1, 7, a)\n  return xs.indices.filter { xs[it] > 0 }.size }";
  private const string Last = "fun f(a: Int): Int = (0 until a).toList().indices.last";
  private const string Count = "fun f(a: Int): Int = (0 until a).toList().indices.count()";
  private const string Reversed = "fun f(a: Int): String = (0 until a).map { \"x\" }.indices.reversed().toList().toString()";
  private const string Loop = "fun f(a: Int): String { val w = (0 until a).map { \"abc\"[it].toString() }\n  var s = \"\"\n  for (i in w.indices.reversed()) s += w[i]\n  return s }";
  private const string Contained = "fun f(a: Int): String = \"${a in listOf(1, 2).indices} ${a !in listOf(1, 2).indices} ${listOf(1, 2).indices.contains(a)}\"";
  private const string OfString = "fun f(a: Int): String = \"abc\".substring(0, a).indices.map { it * 2 }.toString()";
  private const string StringLoop = "fun f(a: Int): String { var s = 0\n  for (i in \"abcd\".substring(0, a).indices) s += i\n  return \"$s ${a - 2 in \"abcd\".substring(0, a).indices}\" }";
  private const string OfSet = "fun f(a: Int): Int = setOf(4, 5, a).indices.last";
  private const string OfArray = "fun f(a: Int): Int = IntArray(a) { it }.indices.reversed().first";
  private const string Chained = "fun f(a: Int): Int? { val xs = listOf(5, -1, 7, a)\n  return xs.indices\n    .filter { xs[it] > 0 }\n    .maxByOrNull { xs[it] } }";
  private const string Empty = "fun f(a: Int): String = \"${(0 until a).toList().indices.isEmpty()} ${(0 until a).toList().indices.reversed().isEmpty()}\"";
  private const string Taken = "fun f(a: Int): Int { val m = mutableListOf(1)\n  val r = m.indices\n  repeat(a) { m.add(2) }\n  return r.last * 10 + m.indices.last }";
  private const string Listed = "fun f(a: Int): String = (0..a).toList().toString() + (a downTo 1 step 2).reversed().toList()";
  private const string Ends = "fun f(a: Int): String = \"${(0 until a).reversed().first} ${(0 until a).reversed().last} ${(1..a step 3).reversed().first}\"";
  private const string Held = "fun f(a: Int): String { val p = 10 downTo 0 step 3\n  val q = (0..a).reversed()\n  return \"${a in p} ${p.contains(a)} ${a in q} ${p.count()} ${q.count()}\" }";

  [TestCase(Filtered, 3, "3")]
  [TestCase(Filtered, -3, "2")]
  [TestCase(Last, 0, "-1")]
  [TestCase(Last, 3, "2")]
  [TestCase(Count, 0, "0")]
  [TestCase(Count, 3, "3")]
  [TestCase(Reversed, 0, "[]")]
  [TestCase(Reversed, 3, "[2, 1, 0]")]
  [TestCase(Loop, 0, "")]
  [TestCase(Loop, 3, "cba")]
  [TestCase(Contained, 1, "true false true")]
  [TestCase(Contained, 3, "false true false")]
  [TestCase(Contained, -3, "false true false")]
  [TestCase(OfString, 0, "[]")]
  [TestCase(OfString, 3, "[0, 2, 4]")]
  [TestCase(StringLoop, 0, "0 false")]
  [TestCase(StringLoop, 4, "6 true")]
  [TestCase(OfSet, 4, "1")]
  [TestCase(OfSet, 3, "2")]
  [TestCase(OfArray, 1, "0")]
  [TestCase(OfArray, 3, "2")]
  [TestCase(Chained, 3, "2")]
  [TestCase(Chained, 9, "3")]
  [TestCase(Empty, 0, "true true")]
  [TestCase(Empty, 1, "false false")]
  [TestCase(Taken, 0, "0")]
  [TestCase(Taken, 3, "3")]
  [TestCase(Listed, 0, "[0][]")]
  [TestCase(Listed, 3, "[0, 1, 2, 3][1, 3]")]
  [TestCase(Listed, -3, "[][]")]
  [TestCase(Ends, 0, "-1 0 0")]
  [TestCase(Ends, 3, "2 0 1")]
  [TestCase(Ends, -3, "-4 0 -3")]
  [TestCase(Held, 4, "true true true 4 5")]
  [TestCase(Held, 5, "false false true 4 6")]
  [TestCase(Held, -1, "false false false 4 0")]
  public void Indices_AreKotlinsIntRange(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase(-1, "Count overflow has happened.")]
  [TestCase(-2, "2147483647")]
  public void TheCountOfMoreThanAnIntCounts_Throws(int a, string expected)
    => Assert.That(Run("fun f(a: Int): String = try { \"\" + (Int.MIN_VALUE..a).count() } catch (e: ArithmeticException) { e.message ?: \"\" }", a), Is.EqualTo(expected));

  [TestCase(0, "-1 true true false")]
  [TestCase(3, "2 false false true")]
  public void Indices_RunInCSharp(int a, string expected) {
    var module = Import("fun f(a: Int): String { val xs = (0 until a).map { it * 3 }\n  return \"${xs.indices.last} ${xs.indices.isEmpty()} ${xs.indices.reversed().toList().isEmpty()} ${(xs.indices step 2).contains(2)}\" }");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [a]), Is.EqualTo(expected), text);
  }

  [TestCase("fun f(a: Int): Int = mapOf(1 to a).indices.last", "PLY1630")]
  [TestCase("fun f(a: Int): Int = (0..a).reversed(1).first", "PLY1630")]
  [TestCase("fun f(a: Int): Boolean = (0..a).contains(1L)", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
