using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>String(CharArray)</c> and <c>Character.toChars</c> in the Kotlin frontend (#2703). What a snippet
/// computes in the interpreter, with <c>kotlinc</c>'s results, and what is refused. The fixture
/// <c>StringsOfChars.kt</c> holds the behavior against <c>kotlinc</c> and the C# backend.
/// </summary>
[TestFixture]
public sealed class KotlinStringsOfCharsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  // A whole array, an empty one, a range of one, of length 0 and up to the end; an array built and written.
  [TestCase("fun f(a: Int): String = String(charArrayOf('a', 'b', 'c')) + a", 1, "abc1")]
  [TestCase("fun f(a: Int): Int = String(CharArray(a)).length", 0, "0")]
  [TestCase("fun f(a: Int): String = String(charArrayOf('a', 'b', 'c'), a, 2)", 1, "bc")]
  [TestCase("fun f(a: Int): String = \"<\" + String(charArrayOf('a', 'b', 'c'), a, 0) + \">\"", 3, "<>")]
  [TestCase("fun f(a: Int): String {\n  val c = CharArray(3) { 'x' }\n  c[a] = 'y'\n  return String(c)\n}", 2, "xxy")]
  public void AStringOfAnArray_HoldsItsCodeUnits(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // The code points 0, 65, 0xFFFF, a surrogate alone, 0x10000, 0x1F1E6 and 0x10FFFF: one code unit
  // below 0x10000, the surrogate pair from there.
  [TestCase(0, "1 0")]
  [TestCase(65, "1 65")]
  [TestCase(0xD800, "1 55296")]
  [TestCase(0xFFFF, "1 65535")]
  [TestCase(0x10000, "2 55296 56320")]
  [TestCase(0x1F1E6, "2 55356 56806")]
  [TestCase(0x10FFFF, "2 56319 57343")]
  public void ToChars_GivesTheCodeUnitsOfACodePoint(int a, string expected)
    => Assert.That(Run("fun f(a: Int): String {\n  val c = Character.toChars(a)\n  val s = String(c)\n  var t = \"\" + c.size\n  for (u in s) t += \" \" + u.code\n  return t\n}", a), Is.EqualTo(expected));

  // A parameter declared Char: its distance to another is an Int, which an Int and a Long add to.
  [TestCase("fun g(c: Char): Int = c - 'A'\nfun f(a: Int): Int = g('A' + a)", 3, "3")]
  [TestCase("fun g(c: Char): Int = 0x1F1E6 + (c - 'A')\nfun f(a: Int): Int = g('A' + a)", 1, "127463")]
  [TestCase("fun g(c: Char): Long = 5L + (c - 'A')\nfun f(a: Int): Long = g('A' + a)", 2, "7")]
  [TestCase("fun g(c: Char): Char = c + 1\nfun f(a: Int): String = \"\" + g('A' + a)", 1, "C")]
  [TestCase("fun g(c: Char) = c + 1\nfun f(a: Int): String = \"\" + g('A' + a) + (g('A') - 'A')", 1, "C1")]
  [TestCase("fun g(c: Char) = c - 'A'\nfun f(a: Int): String = \"\" + (g('A' + a) + 1)", 1, "2")]
  [TestCase("class K {\n  fun g(c: Char): Char = c + 2\n}\nfun f(a: Int): String = \"\" + K().g('A' + a)", 0, "C")]
  public void ACharParameter_IsACharacter(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [Test]
  public void TheFlagOfACountry_IsTwoCodePoints()
    => Assert.That(Run("fun f(a: Int): Int = \"DE\".map { String(Character.toChars(0x1F1E6 + (it - 'A'))) }.joinToString(\"\").length + a", 0), Is.EqualTo("4"));

  // The element of a string a lambda maps is a character, whose distance to another is an Int.
  [TestCase("fun f(a: Int): String = \"\" + \"ab\".map { it - 'a' + a }", 1, "[1, 2]")]
  [TestCase("fun f(a: Int): String = \"\" + \"ab\".mapIndexed { i, c -> c - 'a' + i * a }", 2, "[0, 3]")]
  public void AStringsElement_IsACharacterInTheLambda(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // Just outside the code points, far outside, negative: the hexadecimal digits of the 32 bits.
  [TestCase(0x110000, "Not a valid Unicode code point: 0x110000")]
  [TestCase(-1, "Not a valid Unicode code point: 0xFFFFFFFF")]
  [TestCase(int.MinValue, "Not a valid Unicode code point: 0x80000000")]
  [TestCase(0x7FFFFFFF, "Not a valid Unicode code point: 0x7FFFFFFF")]
  public void NoCodePoint_ThrowsIllegalArgumentException(int a, string message)
    => Assert.That(Run("fun f(a: Int): String = try {\n  \"\" + Character.toChars(a).size\n} catch (e: IllegalArgumentException) {\n  e.message ?: \"\"\n}", a), Is.EqualTo(message));

  [TestCase(2)]
  [TestCase(-1)]
  public void ARangeOutside_Traps(int a)
    => Assert.That(Run("fun f(a: Int): String = String(charArrayOf('a', 'b'), a, 1)", a), Does.Contain("trap: index out of range"));

  // A list of characters; a range of bytes to decode, no argument, two, a string; toChars with no or two arguments.
  [TestCase("typealias W = UShort\nfun f(a: Int): String = \"ab\".map { it + a }.joinToString(\"\")", "PLY1640")]
  [TestCase("fun f(b: ByteArray): String = String(b, 0, 1, 2)", "PLY1630")]
  [TestCase("fun f(): String = String()", "PLY1630")]
  [TestCase("fun f(c: CharArray): String = String(c, 1)", "PLY1630")]
  [TestCase("fun f(s: String): String = String(s)", "PLY1630")]
  [TestCase("fun f(): Int = Character.toChars().size", "PLY1630")]
  [TestCase("fun f(c: CharArray): Int = Character.toChars(65, c, 0)", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
