using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Kotlin's integer progressions as values in the Kotlin frontend (#2552): what a snippet computes in
/// the interpreter, and what is refused with the code of its family. The fixture
/// <c>Progressions.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinProgressionsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Sum = "fun sum(p: IntProgression): Int {\n  var s = 0\n  for (x in p) s = s * 3 + x\n  return s\n}\n";

  // Each way to write one, looped and read; last normalized by the step; empty ones; the ends of Int;
  // a step of a step; a range kept in a local; equality.
  [TestCase(Sum + "fun f(a: Int): Int = sum(0 until a)", 3, "5")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(0..a)", 2, "5")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(0 ..< a)", 3, "5")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(a downTo 1)", 3, "34")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(10 downTo a step 3)", 1, "346")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(1..a step 4)", 10, "33")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(a until 0)", 3, "0")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(a until Int.MIN_VALUE)", 3, "0")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(Int.MAX_VALUE - a..Int.MAX_VALUE) - Int.MAX_VALUE", 1, "2147483642")]
  [TestCase(Sum + "fun f(a: Int): Int = sum(Int.MIN_VALUE + a downTo Int.MIN_VALUE)", 0, "-2147483648")]
  [TestCase(Sum + "fun f(a: Int): Int = sum((0..a step 2) step 3)", 9, "15")]
  [TestCase("fun f(a: Int): Int = (1..a step 4).last", 10, "9")]
  [TestCase("fun f(a: Int): Int = (a downTo 0 step 4).last", 10, "2")]
  [TestCase("fun f(a: Int): Int = (a downTo 0 step 4).step", 10, "-4")]
  [TestCase("fun f(a: Int): Int = (a until 9).first", 4, "4")]
  [TestCase("fun f(a: Int): Boolean = (a until 3).isEmpty()", 3, "true")]
  [TestCase("fun f(a: Int): Boolean = (a downTo 3).isEmpty()", 3, "false")]
  [TestCase("fun f(a: Int): Boolean = (a downTo 3).isEmpty()", 2, "true")]
  [TestCase("fun f(a: Int): Int {\n  val lines: IntRange = 0 until a\n  var n = 0\n  for (x in lines) if (x > 1) break else n += lines.last\n  return n\n}", 5, "8")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n  for (x in (0..a) step 2) n += x\n  return n\n}", 6, "12")]
  [TestCase("fun f(a: Int): Boolean = (1..a step 4) == (1..9 step 4)", 10, "true")]
  [TestCase("fun f(a: Int): Boolean = (a..0) == (5..1)", 3, "true")]
  [TestCase("fun f(a: Int): Boolean = (a..9) != (0..9)", 0, "false")]
  [TestCase("fun f(a: Int): Boolean = listOf(0..a) == listOf(0..2)", 2, "true")]
  public void Progressions_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A step that is not positive throws IllegalArgumentException (Kotlin's message, "Step must be positive, was: 0.").
  [TestCase(0)]
  [TestCase(-1)]
  public void AStepThatIsNotPositive_Throws(int step)
    => Assert.That(Run("fun f(a: Int): Int = (0..9 step a).last", step), Is.EqualTo("trap: argument out of range"));

  [TestCase("fun f(a: Int): String = \"${0..a}\"", "PLY1620")]
  [TestCase("fun f(a: Long): Long = (0L..a).last", "PLY1640")]
  [TestCase("fun f(a: Int): Int = ('a'..'z').first", "PLY1640")]
  [TestCase("fun f(a: Int): Int = (a step 2).first", "PLY1640")]
  [TestCase("fun f(a: LongRange): Int = 0", "PLY1640")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
