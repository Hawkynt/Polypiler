using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>in</c> and <c>!in</c> on strings and on progressions held in properties (#2922): an ordinal search
/// for a <c>String</c> or a <c>Char</c>, <c>contains</c> with <c>ignoreCase</c>, and the elements a range
/// or a stepped progression steps on. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinInTestsTests {

  private static string Run(string source, int a) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a]));
  }

  private const string Strings = "fun f(a: Int): String {\n  val s = \"ab<movie x\" + a\n  val c = if (a > 0) ' ' else 'q'\n  return \"\" + (\"<movie\" in s) + (\"\" in s) + ('%' !in s) + (c in s) + (\"X\" in s) + s.contains('x') + s.contains(\"MOVIE\", ignoreCase = true) + s.contains('Q', true) + \"\".contains(\"\") + (\"ab\" !in \"a\") + s.contains(\"<MOVIE\", a > 0) + s.contains(\"x$a\")\n}";

  private const string Ranges = "val F = 2..6\nval D = 10 downTo 0 step 3\nval E = 5..1\nval U = 0 until 10 step 4\nval M = Int.MIN_VALUE..Int.MAX_VALUE step 2\nclass K { val r = -3..3 }\nfun b(v: Boolean) = if (v) \"1\" else \"0\"\nfun f(a: Int): String {\n  var t = \"\"\n  for (x in listOf(a - 1, a, a + 1, 1, 2, 6, 7, 0, 10, 9, 8, -3, 4)) t += b(x in F) + b(x in D) + b(x in E) + b(x !in U) + b(x in K().r) + b(x in 1..9 step 2) + b(x in 9 downTo 1 step 4) + \" \"\n  val w = when (a) { in F -> \"f\"; in D -> \"d\"; !in U -> \"u\"; else -> \"-\" }\n  return t + w + b(Int.MAX_VALUE in M) + b(Int.MAX_VALUE - 1 in M) + b(Int.MIN_VALUE in M) + b(a in M)\n}";

  // A string and a character in a string, !in, the empty string, ignoreCase constant and not, a Char with ignoreCase.
  [TestCase(Strings, 0, "truetruetruefalsefalsetruetruefalsetruetruefalsetrue")]
  [TestCase(Strings, 3, "truetruetruetruefalsetruetruefalsetruetruetruetrue")]
  public void AStringOrACharInAString_IsKotlins(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // Ranges and stepped progressions held in properties and written in place, at their ends, an empty one,
  // a step that skips the end, the full Int range by 2, and a when.
  [TestCase(Ranges, 0, "0001100 0000100 0101111 0101111 1001100 1001000 0101010 0000100 0101000 0001011 0000000 0001100 1100000 -0111")]
  [TestCase(Ranges, 3, "1001100 1001110 1100000 0101111 1001100 1001000 0101010 0000100 0101000 0001011 0000000 0001100 1100000 f0110")]
  [TestCase(Ranges, 4, "1001110 1100000 1001011 0101111 1001100 1001000 0101010 0000100 0101000 0001011 0000000 0001100 1100000 f0111")]
  [TestCase(Ranges, 7, "1001000 0101010 0000000 0101111 1001100 1001000 0101010 0000100 0101000 0001011 0000000 0001100 1100000 d0110")]
  public void AValueInAProgression_IsOneItStepsOn(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A type without contains; a Long in an IntProgression; an Int in a String.
  [TestCase("fun f(a: Int): Boolean = a in true", "an in test of anything but a range, a progression, a string or a collection")]
  [TestCase("fun f(a: Int): Boolean = a.toLong() in (1..5 step 2)", "in an IntProgression is outside the imported subset")]
  [TestCase("fun f(a: Int): Boolean = a in \"abc\"", "in a String is outside the imported subset")]
  public void OutsideTheSubset_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
