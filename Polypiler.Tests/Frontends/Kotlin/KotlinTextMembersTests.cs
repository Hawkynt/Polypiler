using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The String members of case, numbers, trimming and splitting in the Kotlin frontend (#2692): what a
/// snippet computes in the interpreter, the values <c>kotlinc</c> gives for it, and what is refused
/// with the code of its family. The fixture <c>TextMembers.kt</c> holds the behavior against
/// <c>kotlinc</c> over many more texts.
/// </summary>
[TestFixture]
public sealed class KotlinTextMembersTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // The case mappings: ASCII alone, beyond it with the final sigma and a mapping to two code units,
  // the empty string.
  [TestCase("fun f(s: String): String = s.lowercase() + \"|\" + s.uppercase()", "Abc-7-XyZ", "abc-7-xyz|ABC-7-XYZ")]
  [TestCase("fun f(s: String): String = s.lowercase() + \"|\" + s.uppercase()", "ΣΑΣ straße", "σας straße|ΣΑΣ STRASSE")]
  [TestCase("fun f(s: String): String = s.lowercase() + \"|\" + s.uppercase()", "", "|")]
  [TestCase("fun f(s: String): String = \"\" + s.lowercase().length + s.uppercase()", "İﬁ", "3İFI")]
  public void CaseMappings_AreThoseOfTheJvm(string source, string text, string expected)
    => Assert.That(Run(source, text), Is.EqualTo(expected));

  // equals, startsWith and endsWith ignoring case: by the simple mappings, a flag named, positional,
  // computed and false; a prefix longer than the text; startsWith and endsWith of a Char.
  [TestCase("fun f(a: String, b: String): Boolean = a.equals(b, ignoreCase = true)", "Hello", "hELLO", "true")]
  [TestCase("fun f(a: String, b: String): Boolean = a.equals(b, ignoreCase = true)", "ß", "SS", "false")]
  [TestCase("fun f(a: String, b: String): Boolean = a.equals(b, true)", "İ", "i", "true")]
  [TestCase("fun f(a: String, b: String): Boolean = a.equals(b, true)", "ᾀ", "ᾈ", "true")]
  [TestCase("fun f(a: String, b: String): Boolean = a.equals(b, true)", "K", "\u212A", "true")]
  [TestCase("fun f(a: String, b: String): Boolean = a.equals(b, ignoreCase = false)", "a", "A", "false")]
  [TestCase("fun f(a: String, b: String): Boolean = a.equals(b, a.length > 1)", "ab", "AB", "true")]
  [TestCase("fun f(a: String, b: String): Boolean = a.equals(b, a.length > 1)", "a", "A", "false")]
  [TestCase("fun f(a: String, b: String): String = \"\" + a.startsWith(b, ignoreCase = true) + a.endsWith(b, true)", "Hello", "HE", "truefalse")]
  [TestCase("fun f(a: String, b: String): String = \"\" + a.startsWith(b, ignoreCase = true) + a.endsWith(b, true)", "Hello", "LO", "falsetrue")]
  [TestCase("fun f(a: String, b: String): String = \"\" + a.startsWith(b, ignoreCase = true) + a.endsWith(b, true)", "lo", "hello", "falsefalse")]
  [TestCase("fun f(a: String, b: String): String = \"\" + a.startsWith('H') + a.endsWith('o') + b.startsWith('x') + b.endsWith('x')", "Hello", "", "truetruefalsefalse")]
  public void Comparisons_IgnoreCaseAsJavasRegionMatches(string source, string a, string b, string expected)
    => Assert.That(Run(source, a, b), Is.EqualTo(expected));

  // trim, trimStart and trimEnd of one character and of several; everything trimmed; nothing to trim.
  [TestCase("fun f(s: String): String = s.trimEnd('/') + \"|\" + s.trim('/') + \"|\" + s.trimStart('/')", "//a/b//", "//a/b|a/b|a/b//")]
  [TestCase("fun f(s: String): String = s.trim('.', ' ') + \"|\" + s.trimEnd('.', ' ')", " .a. ", "a| .a")]
  [TestCase("fun f(s: String): String = s.trim('a') + \"|\" + s.trimEnd('x')", "aaa", "|aaa")]
  [TestCase("fun f(s: String): String = s.trim('a')", "", "")]
  public void Trimming_DropsTheGivenCharacters(string source, string text, string expected)
    => Assert.That(Run(source, text), Is.EqualTo(expected));

  // isNullOrEmpty and isNullOrBlank of a String? and a String; ifEmpty and ifBlank, whose lambda runs
  // only where the text is empty or blank, and one of null.
  [TestCase("fun f(s: String): String {\n  val t: String? = if (s == \"-\") null else s\n  return \"\" + t.isNullOrEmpty() + t.isNullOrBlank() + s.isNullOrEmpty() + s.isNullOrBlank()\n}", "-", "truetruefalsefalse")]
  [TestCase("fun f(s: String): String {\n  val t: String? = if (s == \"-\") null else s\n  return \"\" + t.isNullOrEmpty() + t.isNullOrBlank() + s.isNullOrEmpty() + s.isNullOrBlank()\n}", " ", "falsetruefalsetrue")]
  [TestCase("fun f(s: String): String {\n  var runs = 0\n  val e = s.ifEmpty { runs++; \"E\" }\n  val b = s.ifBlank { runs += 10; \"B\" }\n  return e + b + s.ifEmpty { null } + runs\n}", "", "EBnull11")]
  [TestCase("fun f(s: String): String {\n  var runs = 0\n  val e = s.ifEmpty { runs++; \"E\" }\n  val b = s.ifBlank { runs += 10; \"B\" }\n  return e + b + s.ifEmpty { null } + runs\n}", "x", "xxx0")]
  public void Emptiness_HasKotlinsMeaning(string source, string text, string expected)
    => Assert.That(Run(source, text), Is.EqualTo(expected));

  // Numbers from text: the bounds of Int and one past them, a sign alone, the digits of Unicode, the
  // letters of a radix, a radix out of range, the forms that throw with Java's messages.
  [TestCase("2147483647", "2147483647,null,2147483647")]
  [TestCase("2147483648", "null,null,2147483648")]
  [TestCase("-2147483648", "-2147483648,null,-2147483648")]
  [TestCase("-", "null,null,null")]
  [TestCase("", "null,null,null")]
  [TestCase("١٢", "12,18,12")]
  [TestCase("Ｆ", "null,15,null")]
  [TestCase("9223372036854775808", "null,null,null")]
  public void Integers_AreReadAsKotlinReadsThem(string text, string expected)
    => Assert.That(Run("fun f(s: String): String = \"\" + s.toIntOrNull() + \",\" + s.toIntOrNull(16) + \",\" + s.toLongOrNull()", text), Is.EqualTo(expected));

  [TestCase(1, "IAE:radix 1 was not in valid range 2..36")]
  [TestCase(2, "3")]
  [TestCase(36, "37")]
  [TestCase(37, "IAE:radix 37 was not in valid range 2..36")]
  public void ARadix_OutsideTwoToThirtySix_Throws(int radix, string expected)
    => Assert.That(Run("fun f(r: Int): String = try { \"\" + \"11\".toIntOrNull(r) } catch (e: IllegalArgumentException) { \"IAE:\" + e.message }", radix), Is.EqualTo(expected));

  [TestCase("x", "NFE:For input string: \"x\"|NFE:For input string: \"x\" under radix 16")]
  [TestCase("ff", "NFE:For input string: \"ff\"|255")]
  [TestCase("12", "12|18")]
  public void ToInt_ThrowsWithJavasMessage(string text, string expected)
    => Assert.That(Run("fun f(s: String): String {\n  val d = try { \"\" + s.toInt() } catch (e: NumberFormatException) { \"NFE:\" + e.message }\n  val h = try { \"\" + s.toInt(16) } catch (e: NumberFormatException) { \"NFE:\" + e.message }\n  return \"$d|$h\"\n}", text), Is.EqualTo(expected));

  // Floating-point numbers from text: trimmed, with a suffix, NaN and Infinity, the largest Float and
  // past it, no digits, two suffixes, blank text.
  [TestCase(" 1.5f ", "1069547520,4609434218613702656")]
  [TestCase("-Infinity", "-8388608,-4503599627370496")]
  [TestCase("NaN", "NaN,NaN")]
  [TestCase("3.4028235e38", "2139095039,5183643170655547384")]
  [TestCase("3.4028236e38", "2139095040,5183643170920245180")]
  [TestCase(".", "null,null")]
  [TestCase("1.5ff", "null,null")]
  [TestCase("1e", "null,null")]
  [TestCase("  ", "null,null")]
  public void Decimals_AreReadAsJavaReadsThem(string text, string expected)
    => Assert.That(Run("fun bits(v: Float?): String = if (v == null) \"null\" else if (v.isNaN()) \"NaN\" else \"\" + v.toRawBits()\nfun bits(v: Double?): String = if (v == null) \"null\" else if (v.isNaN()) \"NaN\" else \"\" + v.toRawBits()\nfun f(s: String): String = bits(s.toFloatOrNull()) + \",\" + bits(s.toDoubleOrNull())", text), Is.EqualTo(expected));

  [TestCase("  ", "NFE:empty String")]
  [TestCase(" x ", "NFE:For input string: \" x \"")]
  [TestCase("2.5", "4612811918334230528")]
  public void ToDouble_ThrowsWithJavasMessage(string text, string expected)
    => Assert.That(Run("fun f(s: String): String = try { \"\" + s.toDouble().toRawBits() } catch (e: NumberFormatException) { \"NFE:\" + e.message }", text), Is.EqualTo(expected));

  // split of a Char, a constant string, a string that may be empty, several characters; the empty text.
  [TestCase("a,b,,c,", "[a, b, , c, ][a,b,,c,][, a, ,, b, ,, ,, c, ,, ][a, b, , c, ]")]
  [TestCase("", "[][][, ][]")]
  [TestCase("a b\tc", "[a b\tc][a b\tc][, a,  , b, \t, c, ][a b\tc]")]
  public void Split_KeepsEveryPart(string text, string expected)
    => Assert.That(Run("fun f(s: String): String {\n  val empty = if (s.length > 100) \"x\" else \"\"\n  return \"\" + s.split(',') + s.split(\"::\") + s.split(empty) + s.split(',', '\\n')\n}", text), Is.EqualTo(expected));

  [TestCase("a b\tc", "[a, b, c]")]
  public void Split_OfSeveralCharacters_EndsAPartAtAny(string text, string expected)
    => Assert.That(Run("fun f(s: String): String = \"\" + s.split(' ', '\\t')", text), Is.EqualTo(expected));

  // A split with a limit, a regular expression or no delimiter; a comparison with a parameter of
  // another name; ifEmpty with a lambda of a number; a trim with a named argument.
  [TestCase("fun f(s: String) = s.split(',', limit = 2)", "PLY1620")]
  [TestCase("fun f(s: String) = s.split()", "PLY1620")]
  [TestCase("fun f(s: String) = s.equals(\"a\", strict = true)", "PLY1620")]
  [TestCase("fun f(s: String) = s.ifEmpty { 3 }", "PLY1620")]
  [TestCase("fun f(s: String) = s.trim(chars = 'a')", "PLY1620")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  /// <summary>The case mapping's functions and tables join the module only where it maps case.</summary>
  [Test]
  public void TheCaseMapping_JoinsTheModuleWhereItIsUsed() {
    var plain = Import("fun f(s: String): Int = s.length");
    var mapped = Import("fun f(s: String): String = s.lowercase()");
    Assert.Multiple(() => {
      Assert.That(plain.Functions.Select(function => function.Name), Has.None.StartsWith("kotlin_case_"));
      Assert.That(mapped.Functions.Select(function => function.Name), Has.Some.EqualTo("kotlin_case_StrLower"));
      Assert.That(mapped.Constants.Select(constant => constant.Name), Has.Some.StartsWith("kotlin_case_Lower"));
    });
  }

}
