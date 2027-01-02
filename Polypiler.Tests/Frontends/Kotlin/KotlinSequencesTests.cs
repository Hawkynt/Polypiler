using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Chains from <c>generateSequence</c> in the Kotlin frontend (#2697): fused into one loop that runs
/// the lambdas in the lazy order of the sequence. What a snippet computes in the interpreter and what
/// is refused; the expected values are <c>kotlinc</c>'s. The fixture <c>Sequences.kt</c> holds the
/// behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinSequencesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Countdown = "generateSequence(a) { if (it > 0) it - 1 else null }";

  // Each step and end: takeWhile, filter, filterNot, map; toList, first, first { }, firstOrNull,
  // firstOrNull { }; a seed, a nullable seed, none; a next that ends the sequence with null.
  [TestCase("fun f(a: Int): String = \"\" + generateSequence(a) { it + 2 }.takeWhile { it < 10 }.toList()", 3, "[3, 5, 7, 9]")]
  [TestCase("fun f(a: Int): Int = generateSequence(1) { it * a }.first { it > 20 }", 3, "27")]
  [TestCase("fun f(a: Int): String = \"\" + " + Countdown + ".toList()", 3, "[3, 2, 1, 0]")]
  [TestCase("fun f(a: Int): String = \"\" + generateSequence(if (a > 0) a else null) { if (it > 100) it else null }.firstOrNull()", 2, "2")]
  [TestCase("fun f(a: Int): String = \"\" + generateSequence(if (a > 0) a else null) { if (it > 100) it else null }.firstOrNull()", 200, "200")]
  [TestCase("fun f(a: Int): String = try {\n  \"\" + " + Countdown + ".filter { it > 5 }.first()\n} catch (e: NoSuchElementException) {\n  \"${e.message}\"\n}", 7, "7")]
  [TestCase("fun f(a: Int): String = generateSequence(2) { it + 1 }.map { \"n$it\" }.first { it.length > a }", 1, "n2")]
  [TestCase("fun f(a: Int): String {\n  var n = a\n  return \"\" + generateSequence { if (n > 0) n-- else null }.filterNot { it % 2 == 0 }.toList()\n}", 5, "[5, 3, 1]")]
  [TestCase("fun f(a: Int): Long = generateSequence(a.toLong()) { it * 3L }.map { it + 1L }.first { it > 1000000000000L }", 1, "2541865828330")]
  [TestCase("fun f(a: Int): String = \"\" + generateSequence(a) { if (it < 3) it + 1 else null }.firstOrNull { it > 2 }", 0, "3")]
  [TestCase("fun f(a: Int): String = \"\" + generateSequence(a) { if (it < 3) it + 1 else null }.firstOrNull { it > 2 }", 5, "5")]
  public void AChain_RunsAsTheSequence(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // The edges: a nullable seed that is null, a next that ends at once, a takeWhile that fails on the
  // first element, a first that finds nothing, a first that matches the seed.
  [TestCase("fun f(a: Int): String = \"\" + generateSequence(if (a > 0) a else null) { if (it > 100) it else null }.firstOrNull()", 0, "null")]
  [TestCase("fun f(a: Int): String = \"\" + " + Countdown + ".toList()", 0, "[0]")]
  [TestCase("fun f(a: Int): String {\n  var n = a\n  return \"\" + generateSequence { if (n > 0) n-- else null }.filterNot { it % 2 == 0 }.toList()\n}", 0, "[]")]
  [TestCase("fun f(a: Int): String = \"\" + generateSequence(a) { it + 1 }.takeWhile { it < 0 }.toList()", 0, "[]")]
  [TestCase("fun f(a: Int): String = try {\n  \"\" + " + Countdown + ".filter { it > 5 }.first()\n} catch (e: NoSuchElementException) {\n  \"${e.message}\"\n}", 3, "Sequence is empty.")]
  [TestCase("fun f(a: Int): String = try {\n  \"\" + " + Countdown + ".first { it > 4 }\n} catch (e: NoSuchElementException) {\n  \"${e.message}\"\n}", 3, "Sequence contains no element matching the predicate.")]
  [TestCase("fun f(a: Int): String = try {\n  \"\" + " + Countdown + ".first { it > 4 }\n} catch (e: NoSuchElementException) {\n  \"${e.message}\"\n}", 9, "9")]
  public void TheEdges_AreTheSequences(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // The lazy order: next runs only for one more element the chain asks for.
  [TestCase("fun f(a: Int): Int {\n  var calls = 0\n  val r = generateSequence(a) { calls++; it + 1 }.takeWhile { it < a + 3 }.toList()\n  return calls * 10 + r.size\n}", 0, "33")]
  [TestCase("fun f(a: Int): Int {\n  var calls = 0\n  val r = generateSequence(a) { calls++; it + 1 }.first { it >= 0 }\n  return calls * 10 + r\n}", 5, "5")]
  public void Next_RunsOnlyWhenAsked(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [Test]
  public void AFunctionOfTheProgram_NamedGenerateSequence_IsCalled()
    => Assert.That(Run("fun generateSequence(a: Int, f: (Int) -> Int): List<Int> = listOf(f(a))\nfun f(a: Int): Int = generateSequence(a) { it + 1 }.first()", 1), Is.EqualTo("2"));

  // A sequence kept as a value, a step outside the subset, a named argument, a safe call, an end with
  // arguments it does not take, a sequence of characters.
  [TestCase("fun f(): Int {\n  val s = generateSequence(1) { it + 1 }\n  return 0\n}", "PLY1630")]
  [TestCase("fun f(): String = \"\" + generateSequence(1) { it + 1 }.take(3).toList()", "PLY1630")]
  [TestCase("fun f(): Int = generateSequence(seed = 1) { it + 1 }.first()", "PLY1630")]
  [TestCase("fun f(): Int = generateSequence(1, 2) { it + 1 }.first()", "PLY1630")]
  [TestCase("fun f(): Int? = generateSequence(1) { it + 1 }?.first()", "PLY1630")]
  [TestCase("fun f(): String = \"\" + generateSequence(1) { it + 1 }.toList { true }", "PLY1630")]
  [TestCase("fun f(): Int = generateSequence(1) { it + 1 }.first(2)", "PLY1630")]
  [TestCase("typealias W = UShort\nfun f(): String = \"\" + generateSequence('a') { it + 1 }.first()", "PLY1640")]
  [TestCase("fun f(): String = \"\" + generateSequence(1) { \"x\" }.first()", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
