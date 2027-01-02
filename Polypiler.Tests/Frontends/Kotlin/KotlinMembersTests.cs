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
/// The everyday members of <c>String</c>, of the arrays of numbers and of <c>Array&lt;T&gt;</c> (#2582,
/// #4380): what each computes in the interpreter and in C#, on the boundaries Kotlin's standard library
/// draws, the exceptions it throws, and what stays refused. The fixture <c>Members.kt</c> holds the
/// behavior against <c>kotlinc</c>; the expected values here are kotlinc 2.4.21's.
/// </summary>
[TestFixture]
public sealed class KotlinMembersTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // Kotlin's white space: U+001C to U+001F and the no-break spaces are, U+0085 is not.
  [TestCase("fun f(a: Int): Int = \"\\u001F x \\u0085\".trim().length + a", 0, "3")]
  [TestCase("fun f(a: Int): Int = \"\\u00A0x\\u2007\".trim().length + a", 0, "1")]
  [TestCase("fun f(a: Int): Int = \"  x \".trimStart().length * 10 + \"  x \".trimEnd().length + a", 0, "23")]
  [TestCase("fun f(a: Int): Int = \"\".trim().length + \"   \".trim().length + a", 0, "0")]
  [TestCase("fun f(a: Int): Boolean = \" \\t \".isBlank() && \"\".isBlank() && !\"\\u0085\".isBlank() && \"\\u001C\".isBlank() && \"x\".isNotBlank()", 0, "true")]
  [TestCase("fun f(a: Int): Boolean = \"\".isEmpty() && \"x\".isNotEmpty() && !\"x\".isEmpty()", 0, "true")]
  public void BlanknessAndTrim_FollowKotlinsWhiteSpace(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  private const string Parts = "fun g(s: String): String = s.substringBefore(\".\") + \"|\" + s.substringAfter('.') + \"|\" + s.substringBeforeLast('.') + \"|\" + s.substringAfterLast(\".\") + \"|\" + s.substringAfter(\".\", \"none\") + \"|\" + s.substringBeforeLast('.', \"none\")\n";

  [TestCase(Parts + "fun f(a: Int): Int = if (g(\"a.b.c\") == \"a|b.c|a.b|c|b.c|a.b\") 1 else 0", "1")]
  [TestCase(Parts + "fun f(a: Int): Int = if (g(\"abc\") == \"abc|abc|abc|abc|none|none\") 1 else 0", "1")]
  [TestCase(Parts + "fun f(a: Int): Int = if (g(\"\") == \"||||none|none\") 1 else 0", "1")]
  [TestCase(Parts + "fun f(a: Int): Int = if (g(\".\") == \"|||||\") 1 else 0", "1")]
  [TestCase("fun f(a: Int): Int = if (\"abc\".substringBefore(\"\") + \"|\" + \"abc\".substringAfter(\"\") + \"|\" + \"abc\".substringBeforeLast(\"\") + \"|\" + \"abc\".substringAfterLast(\"\") == \"|abc|ab|c\") 1 else 0", "1")]
  [TestCase("fun f(a: Int): Int = if (\"pre-x\".removePrefix(\"pre-\") + \"x.kt\".removeSuffix(\".kt\") + \"x\".removePrefix(\"y\") + \"x\".removeSuffix(\"\") == \"xxxx\") 1 else 0", "1")]
  public void Substrings_AroundADelimiter(string source, string expected)
    => Assert.That(Run(source, 0), Is.EqualTo(expected));

  // Java's String clamps the start: below 0 searches from 0 forward and finds nothing backward, past
  // the end from the end; the last index is lastIndexOf's default start.
  [TestCase("fun f(a: Int): Int = \"abcabc\".indexOf(\"c\", a)", 3, "5")]
  [TestCase("fun f(a: Int): Int = \"abcabc\".indexOf(\"c\", a)", -5, "2")]
  [TestCase("fun f(a: Int): Int = \"abcabc\".indexOf(\"c\", a)", 99, "-1")]
  [TestCase("fun f(a: Int): Int = \"abc\".indexOf(\"\", a)", 99, "3")]
  [TestCase("fun f(a: Int): Int = \"abcabc\".lastIndexOf(\"c\", a)", 4, "2")]
  [TestCase("fun f(a: Int): Int = \"abcabc\".lastIndexOf(\"c\", a)", -1, "-1")]
  [TestCase("fun f(a: Int): Int = \"abcabc\".lastIndexOf(\"c\", a)", 99, "5")]
  [TestCase("fun f(a: Int): Int = \"abc\".lastIndexOf(\"\") + a", 0, "2")]
  [TestCase("fun f(a: Int): Int = \"abcabc\".indexOf('c', a) * 10 + \"abc\".lastIndexOf('a', 99) + \"abc\".indexOf('z')", 3, "49")]
  [TestCase("fun f(a: Int): Int = \"abcabc\".indexOf(\"b\") * 10 + \"abcabc\".lastIndexOf('b') + a", 0, "14")]
  public void Searches_ClampTheirStartAsJavaDoes(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f(a: Int): Int = (\"abc\".padStart(a) + \"|\" + \"abc\".padEnd(a, '*')).length * 100 + \"abc\".padStart(a, '0').indexOf('a')", 5, "1102")]
  [TestCase("fun f(a: Int): Int = \"abc\".padStart(a).length", 2, "3")]
  [TestCase("fun f(a: Int): Int = \"ab\".repeat(a).length", 3, "6")]
  [TestCase("fun f(a: Int): Int = \"ab\".repeat(a).length", 0, "0")]
  [TestCase("fun f(a: Int): Int = \"kotlin\".take(a).length * 1000 + \"kotlin\".drop(a).length * 100 + \"kotlin\".takeLast(a).length * 10 + \"kotlin\".dropLast(a).length", 2, "2424")]
  [TestCase("fun f(a: Int): Int = \"kotlin\".take(a).length * 1000 + \"kotlin\".drop(a).length * 100 + \"kotlin\".takeLast(a).length * 10 + \"kotlin\".dropLast(a).length", 0, "606")]
  [TestCase("fun f(a: Int): Int = \"kotlin\".take(a).length * 1000 + \"kotlin\".drop(a).length * 100 + \"kotlin\".takeLast(a).length * 10 + \"kotlin\".dropLast(a).length", 6, "6060")]
  [TestCase("fun f(a: Int): Int = \"kotlin\".take(a).length * 1000 + \"kotlin\".drop(a).length * 100 + \"kotlin\".takeLast(a).length * 10 + \"kotlin\".dropLast(a).length", 7, "6060")]
  [TestCase("fun f(a: Int): Boolean = \"kotlin\".take(a) == \"ko\" && \"kotlin\".takeLast(a) == \"in\" && \"kotlin\".drop(4) == \"in\" && \"kotlin\".dropLast(4) == \"ko\"", 2, "true")]
  public void PaddingRepetitionTakeAndDrop(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f(a: Int): Int = \"abc\".padStart(a).length", -1, "Desired length -1 is less than zero.")]
  [TestCase("fun f(a: Int): Int = \"abc\".padEnd(a).length", -1, "Desired length -1 is less than zero.")]
  [TestCase("fun f(a: Int): Int = \"ab\".repeat(a).length", -1, "Count 'n' must be non-negative, but was -1.")]
  [TestCase("fun f(a: Int): Int = \"abc\".take(a).length", -1, "Requested character count -1 is less than zero.")]
  [TestCase("fun f(a: Int): Int = \"abc\".dropLast(a).length", -2, "Requested character count -2 is less than zero.")]
  public void ANegativeCount_ThrowsIllegalArgumentException(string source, int a, string message) {
    var module = Import("fun g(a: Int): String = try { \"\" + h(a) } catch (e: IllegalArgumentException) { \"\" + e.message }\n" + source.Replace("fun f(", "fun h(", StringComparison.Ordinal) + "\nfun f(a: Int): Boolean = g(a) == \"" + message + "\"");
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a])), Is.EqualTo("true"));
  }

  [TestCase("fun f(a: Int): Int = \"xyz\".first().code * 1000 + \"xyz\".last().code + a", 0, "120122")]
  [TestCase("fun f(a: Int): Int = if (\"xyz\".getOrNull(a) == 'z') 1 else if (\"xyz\".getOrNull(a) == null) 2 else 0", 2, "1")]
  [TestCase("fun f(a: Int): Int = if (\"xyz\".getOrNull(a) == 'z') 1 else if (\"xyz\".getOrNull(a) == null) 2 else 0", 3, "2")]
  [TestCase("fun f(a: Int): Int = if (\"xyz\".getOrNull(a) == 'z') 1 else if (\"xyz\".getOrNull(a) == null) 2 else 0", -1, "2")]
  [TestCase("fun f(a: Int): Int = try { \"\".first().code } catch (e: NoSuchElementException) { a }", 7, "7")]
  [TestCase("fun f(a: Int): Int = try { \"\".last().code } catch (e: NoSuchElementException) { a }", 8, "8")]
  public void FirstLastAndGetOrNull(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f(a: Int): Boolean = \"abc\".replace(\"\", \"-\") == \"-a-b-c-\" && \"aaa\".replace(\"aa\", \"b\") == \"ba\" && \"a.b\".replace('.', '/') == \"a/b\"", "true")]
  [TestCase("fun e(a: Int): String = if (a > 0) \"\" else \"b\"\nfun f(a: Int): Boolean = \"abc\".replace(e(a), \"-\") == \"-a-b-c-\" && \"abc\".replace(e(0), \"\") == \"ac\"", "true")]
  [TestCase("var s: String? = null\nfun f(a: Int): Int {\n  s = if (a > 0) \"set\" else null\n  return s.orEmpty().length\n}", "3")]
  public void ReplaceAndOrEmpty(string source, string expected)
    => Assert.That(Run(source, 1), Is.EqualTo(expected));

  [TestCase("fun f(a: Int): Int = intArrayOf(1, 2, 3).copyOf(a).size", 5, "5")]
  [TestCase("fun f(a: Int): Int = intArrayOf(1, 2, 3).copyOf(a).size", 0, "0")]
  [TestCase("fun f(a: Int): Int {\n  val c = intArrayOf(1, 2, 3).copyOf(a)\n  return c[a - 1] + c[0] * 10\n}", 5, "10")]
  [TestCase("fun f(a: Int): Int {\n  val c = intArrayOf(1, 2, 3).copyOf(a)\n  return c[a - 1] + c[0] * 10\n}", 2, "12")]
  [TestCase("fun f(a: Int): Int {\n  val s = longArrayOf(1, 2)\n  val c = s.copyOf()\n  c[0] = 9\n  return (s[0] * 10 + c[0]).toInt() + a\n}", 0, "19")]
  [TestCase("fun f(a: Int): Int {\n  val c = byteArrayOf(1, 2, 3, 4).copyOfRange(a, 3)\n  return c.size * 10 + c[0]\n}", 1, "22")]
  [TestCase("fun f(a: Int): Int = byteArrayOf(1, 2, 3).copyOfRange(a, 3).size", 3, "0")]
  [TestCase("fun f(a: Int): Int = try { intArrayOf(1, 2, 3).copyOfRange(2, a).size } catch (e: IllegalArgumentException) { -1 }", 1, "-1")]
  [TestCase("fun f(a: Int): Int = try { intArrayOf(1, 2, 3).copyOfRange(0, a).size } catch (e: IndexOutOfBoundsException) { -2 }", 4, "-2")]
  [TestCase("fun f(a: Int): Int = try { intArrayOf(1, 2, 3).copyOfRange(a, 2).size } catch (e: IndexOutOfBoundsException) { -3 }", -1, "-3")]
  [TestCase("fun f(a: Int): Int = try { doubleArrayOf(1.0).copyOf(a).size } catch (e: Exception) { -4 }", -1, "-4")]
  public void Copies_OfTheWholeALengthAndARange(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  private const string Into = "fun code(t: IntArray): Int {\n  var c = 0\n  for (v in t) c = c * 10 + v\n  return c\n}\n";

  [TestCase(Into + "fun f(a: Int): Int = code(intArrayOf(1, 2, 3).copyInto(IntArray(4), a))", 1, "123")]
  [TestCase(Into + "fun f(a: Int): Int = code(intArrayOf(1, 2, 3).copyInto(IntArray(4), a, 1, 3))", 2, "23")]
  [TestCase(Into + "fun f(a: Int): Int {\n  val s = intArrayOf(1, 2, 3, 4)\n  s.copyInto(s, destinationOffset = a, endIndex = 3)\n  return code(s)\n}", 1, "1123")]
  [TestCase(Into + "fun f(a: Int): Int {\n  val s = intArrayOf(1, 2, 3, 4)\n  s.copyInto(startIndex = a, destination = s)\n  return code(s)\n}", 2, "3434")]
  [TestCase(Into + "fun f(a: Int): Int = try { code(intArrayOf(1, 2, 3).copyInto(IntArray(2), a)) } catch (e: IndexOutOfBoundsException) { -1 }", 0, "-1")]
  [TestCase(Into + "fun f(a: Int): Int = try { code(intArrayOf(1, 2, 3).copyInto(IntArray(4), a)) } catch (e: IndexOutOfBoundsException) { -1 }", -1, "-1")]
  [TestCase(Into + "fun f(a: Int): Int = try { code(intArrayOf(1, 2, 3).copyInto(IntArray(4), 0, 2, a)) } catch (e: IndexOutOfBoundsException) { -1 }", 1, "-1")]
  public void CopyInto_CopiesARangeAsArraycopyDoes(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f(a: Int): Int = intArrayOf(4, 5).getOrElse(a) { it * -10 }", 1, "5")]
  [TestCase("fun f(a: Int): Int = intArrayOf(4, 5).getOrElse(a) { it * -10 }", 2, "-20")]
  [TestCase("fun f(a: Int): Int = intArrayOf(4, 5).getOrElse(a) { i ->\n  val d = i * 2\n  d + 1\n}", -1, "-1")]
  [TestCase("fun f(a: Int): Int = intArrayOf(4, 5).getOrNull(a) ?: -7", 0, "4")]
  [TestCase("fun f(a: Int): Int = intArrayOf(4, 5).getOrNull(a) ?: -7", 2, "-7")]
  [TestCase("fun f(a: Int): Int = intArrayOf(4, 5).get(a)", 1, "5")]
  [TestCase("fun f(a: Int): Int = intArrayOf(4, 5, 6).first() * 10 + intArrayOf(4, 5, 6).last() + a", 0, "46")]
  [TestCase("fun f(a: Int): Int = try { IntArray(a).first() } catch (e: NoSuchElementException) { -1 }", 0, "-1")]
  [TestCase("fun f(a: Int): Int = try { IntArray(a).last() } catch (e: NoSuchElementException) { -1 }", 0, "-1")]
  [TestCase("fun f(a: Int): Int = if (charArrayOf('a', 'b').last() == 'b' && charArrayOf('q').first() == 'q') 1 else a", 0, "1")]
  [TestCase("fun f(a: Int): Boolean = IntArray(a).isEmpty() && !IntArray(a + 1).isEmpty() && LongArray(1).isNotEmpty()", 0, "true")]
  public void Elements_AtAnIndexFirstAndLast(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f(a: Int): Int = (intArrayOf(3, a, -2).maxOrNull() ?: 100) * 1000 + (intArrayOf(3, a, -2).minOrNull() ?: 100)", 9, "8998")]
  [TestCase("fun f(a: Int): Int = (IntArray(a).maxOrNull() ?: 100) + (IntArray(a).minOrNull() ?: 100)", 0, "200")]
  [TestCase("fun f(a: Int): Long = (longArrayOf(5L, -1L).maxOrNull() ?: 0L) + a", 0, "5")]
  [TestCase("fun f(a: Int): Int = intArrayOf(Int.MAX_VALUE, a).sum()", 1, "-2147483648")]
  [TestCase("fun f(a: Int): Int = byteArrayOf(127, 1).sum() + a", 0, "128")]
  [TestCase("fun f(a: Int): Long = longArrayOf(Long.MAX_VALUE, 1L).sum() + a", 0, "-9223372036854775808")]
  [TestCase("fun f(a: Int): Double = doubleArrayOf(0.5, 0.25).sum() + a", 0, "f:3fe8000000000000")]
  [TestCase("fun f(a: Int): Int = intArrayOf(1, 2, a).toList().size", 3, "3")]
  [TestCase("fun f(a: Int): Boolean = intArrayOf(1, a).contentEquals(intArrayOf(1, 2)) && !intArrayOf(1).contentEquals(intArrayOf(1, 2))", 2, "true")]
  [TestCase("fun f(a: Int): Boolean = doubleArrayOf(Double.NaN).contentEquals(doubleArrayOf(Double.NaN)) && !doubleArrayOf(0.0).contentEquals(doubleArrayOf(-0.0))", 0, "true")]
  public void ExtremesSumsListsAndContents(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f(s: String): String = s.lowercase(java.util.Locale.ROOT)", "PLY1620")]
  [TestCase("fun f(s: String): String = s.trim { it == 'x' }", "PLY1620")]
  [TestCase("fun f(s: String): String = s.removePrefix(1)", "PLY1620")]
  [TestCase("fun f(s: String): String = s.substringBefore(1)", "PLY1620")]
  [TestCase("fun f(s: String): String = s.padStart(3, \"0\")", "PLY1620")]
  [TestCase("fun f(a: IntArray): IntArray = a.copyInto(LongArray(2))", "PLY1620")]
  [TestCase("fun f(a: IntArray): IntArray = a.copyInto(endIndex = 2)", "PLY1630")]
  [TestCase("fun f(a: IntArray): IntArray = a.copyInto(a, offset = 2)", "PLY1630")]
  [TestCase("fun f(a: IntArray): IntArray = a.copyInto(a, 1, 2, 3, 4)", "PLY1620")]
  [TestCase("fun f(a: IntArray): IntArray = a.copyInto(a, destination = a)", "PLY1630")]
  [TestCase("fun f(a: Array<String>): Array<String> = a.copyOf()", "PLY1620")]
  [TestCase("fun f(a: DoubleArray): Int = a.indexOf(0.0)", "PLY1620")]
  [TestCase("fun f(a: IntArray): Boolean = a.contentEquals(LongArray(1))", "PLY1620")]
  [TestCase("fun f(a: IntArray): Int = a.reversed().size", "PLY1620")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }

  private const string Words = "fun f(a: Int): String { val xs = arrayOf(\"p\", \"q\", \"r\")\n  xs.reverse()\n  return xs.joinToString() }";
  private const string Numbers = "fun f(a: Int): String { val xs = intArrayOf(1, 2, 3)\n  xs.reverse()\n  return xs.joinToString() }";
  private const string Pair = "fun f(a: Int): String { val xs = intArrayOf(1, 2)\n  xs.reverse()\n  return xs.joinToString() }";
  private const string None = "fun f(a: Int): String { val xs = IntArray(0)\n  xs.reverse()\n  return xs.joinToString() }";
  private const string One = "fun f(a: Int): String { val xs = arrayOf(\"z\")\n  xs.reverse()\n  return xs.joinToString() }";
  private const string Alias = "fun show(xs: IntArray): String = xs.joinToString()\n"
    + "fun f(a: Int): String {\n  val xs = intArrayOf(1, 2, 3)\n  val alias = xs\n  xs.reverse()\n  return show(alias) + \" \" + xs.joinToString()\n}";
  private const string ThroughAParameter = "fun show(xs: IntArray): String = xs.joinToString()\n"
    + "fun f(a: Int): String {\n  val xs = intArrayOf(1, 2, 3)\n  xs.reverse()\n  return show(xs)\n}";

  // reverse() of an array: its elements swapped towards the middle, in the array itself, so that an alias
  // of it and a function given it see the new order; nothing is copied and it gives no value.
  [TestCase(Words, "r, q, p", TestName = "{m}(an Array of strings)")]
  [TestCase(Numbers, "3, 2, 1", TestName = "{m}(an array of numbers)")]
  [TestCase(Pair, "2, 1", TestName = "{m}(an even length)")]
  [TestCase(None, "", TestName = "{m}(an empty array)")]
  [TestCase(One, "z", TestName = "{m}(one element)")]
  [TestCase(Alias, "3, 2, 1 3, 2, 1", TestName = "{m}(an alias sees the new order)")]
  [TestCase(ThroughAParameter, "3, 2, 1", TestName = "{m}(a parameter sees the new order)")]
  public void Reverse_TurnsAnArrayAboutInPlace(string source, string expected)
    => Assert.That(Run(source, 0), Is.EqualTo(expected));

  [Test]
  public void TheReversals_RunInCSharp() {
    var cases = new (string Source, string Expected)[] { (Words, "r, q, p"), (Numbers, "3, 2, 1"), (Pair, "2, 1"), (None, ""), (One, "z"), (Alias, "3, 2, 1 3, 2, 1"), (ThroughAParameter, "3, 2, 1") };
    Assert.Multiple(() => {
      foreach (var (source, expected) in cases) {
        var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
        Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [0]), Is.EqualTo(expected), text);
      }
    });
  }

  [TestCase("fun f(a: IntArray): Unit = a.reverse(1)")]
  [TestCase("fun f(a: Array<String>): Unit = a.reverse(1)")]
  [TestCase("fun f(a: IntArray): Unit = a.reverse { }")]
  [TestCase("fun f(a: MutableList<Int>): Unit = a.reverse()")]
  [TestCase("fun f(a: IntArray): IntArray = a.reversedArray()")]
  public void TheOtherFormsOfReverse_AreRefused(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member("PLY1620"), string.Join("\n", result.Diagnostics));
    });
  }

}
