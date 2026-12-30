using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Kotlin's regular expressions in the Kotlin frontend (#2698): constant patterns of
/// <c>java.util.regex</c> translated into the canonical form of <c>RegexExec</c> with Java's meaning,
/// and the members of <c>Regex</c>, <c>MatchResult</c> and <c>String</c> that take them. What a snippet
/// computes in the interpreter, with <c>kotlinc</c>'s results as the expected values, and what is
/// refused. The fixture <c>Regexes.kt</c> holds the behavior against <c>kotlinc</c> and the C# backend.
/// </summary>
[TestFixture]
public sealed class KotlinRegexTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, string text)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [text]));

  // Every member; Java's $, \Z, \z and \A before and between the line terminators; empty matches;
  // (?i) scoped and not, IGNORE_CASE with Unicode's simple case mapping; surrogate pairs; \b and \B
  // over ASCII; each quantifier, greedy and lazy; the escapes; lookaround; lines(); joinToString
  // without a transform.
  [TestCase("fun f(s: String): String = \"\" + Regex(\"\\\\bFSK\\\\D*(\\\\d{1,2})\").find(s)?.groupValues", "FSK 16", "[FSK 16, 16]")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"\\\\bFSK\\\\D*(\\\\d{1,2})\").find(s)?.groupValues", "XFSK 16", "null")]
  [TestCase("fun f(s: String): String = s.replace(Regex(\"[._\\\\-]+\"), \" \")", "a.b__c", "a b c")]
  [TestCase("fun f(s: String): String = \"\" + s.split(Regex(\"\\\\s+\"))", " a b ", "[, a, b, ]")]
  [TestCase("fun f(s: String): String = \"\" + s.split(Regex(\",\"))", "a,b,,", "[a, b, , ]")]
  [TestCase("fun f(s: String): String = \"\" + s.split(Regex(\"\"))", "abc", "[, a, b, c, ]")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"^a$\").matches(s)", "a\u000A", "false")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"^a$\").containsMatchIn(s)", "a\u000A", "true")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"a$\").containsMatchIn(s)", "a\u000D\u000A", "true")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"a\\\\r$\").containsMatchIn(s)", "a\u000D\u000A", "false")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"a$\").containsMatchIn(s)", "a\u000A\u000A", "false")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"a\\\\Z\").containsMatchIn(s)", "a\u2028", "true")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"a\\\\z\").containsMatchIn(s)", "a\u000A", "false")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"\\\\Aa\").containsMatchIn(s)", "ba", "false")]
  [TestCase("fun f(s: String): String = s.replace(Regex(\"x*\"), \"-\")", "abc", "-a-b-c-")]
  [TestCase("fun f(s: String): String = s.replaceFirst(Regex(\"b+\"), \"\\\\$\")", "abbcb", "a$cb")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"(a)|b\").find(s)?.groupValues", "b", "[b, ]")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"(a)|b\").find(s)?.range?.last", "xb", "1")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"((?i)a)b\").matches(s)", "Ab", "true")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"((?i)a)b\").matches(s)", "AB", "false")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"(?i:a)b\").matches(s)", "AB", "false")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"(?i)a(?-i)b\").matches(s)", "Ab", "true")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"(?i)a(?-i)b\").matches(s)", "AB", "false")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"k\", RegexOption.IGNORE_CASE).findAll(s).count()", "kK\u212A", "3")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"(?i)[a-c]\").matches(s)", "B", "true")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"(?i)[^a]\").matches(s)", "A", "false")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"(?i)\u00E9\").matches(s)", "\u00C9", "false")]
  [TestCase("fun f(s: String): String = s.replace(Regex(\".\"), \"x\")", "\uD83D\uDE00a", "xx")]
  [TestCase("fun f(s: String): String = s.replace(Regex(\"[^a]\"), \"x\")", "\uD83D\uDE00a", "xa")]
  [TestCase("fun f(s: String): String = s.replace(Regex(\"\\\\W\"), \"x\")", "\uD83D\uDE00a", "xa")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"\\\\bx\").findAll(s).count()", "\u00E9x x", "2")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"x\\\\B\").findAll(s).count()", "xx x", "1")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"a{2}\").matches(s)", "aa", "true")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"a{2,}\").matches(s)", "aaa", "true")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"a{1,2}?\").find(s)?.value", "aa", "a")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"a+?b\").find(s)?.value", "aaab", "aaab")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"a}\").matches(s)", "a}", "true")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"\\\\s\").findAll(s).count()", "\u0009\u000A\u000B\u000C\u000D \u00A0", "6")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"[\\\\d\\\\w-]+\").find(s)?.value", "-a1_ b", "-a1_")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"[a-]+\").find(s)?.value", "a-a", "a-a")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"\\\\t|\\\\x41|\\\\u00E9|\\\\0102|\\\\cA|\\\\.|\\\\e\").findAll(s).count()", "\u0009A\u00E9B\u0001.\u001B", "7")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"(?=a)\").findAll(s).count()", "aaa", "3")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"(?<=a)b\").findAll(s).count()", "abcb", "1")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"(?<!a)b\").findAll(s).count()", "abcb", "1")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"a(?!b)\").findAll(s).count()", "abac", "1")]
  [TestCase("fun f(s: String): String = \"\" + s.matches(Regex(\"a|ab\"))", "ab", "true")]
  [TestCase("fun f(s: String): String = \"\" + s.contains(Regex(\"\\\\d\"))", "x1", "true")]
  [TestCase("fun f(s: String): String = \"\" + \"\\\\d\".toRegex().containsMatchIn(s)", "x", "false")]
  [TestCase("fun f(s: String): String = \"\" + \"a\".toRegex(RegexOption.IGNORE_CASE).matches(s)", "A", "true")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"a|ab\").matchEntire(s)?.value", "ab", "ab")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"a|ab\").matchEntire(s)?.value", "abc", "null")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"(\\\\d+)-(\\\\d+)?\").findAll(s).map { it.groupValues }.toList()", "1-2 3-", "[[1-2, 1, 2], [3-, 3, ]]")]
  [TestCase("fun f(s: String): String = \"\" + s.lines()", "a\u000D\u000Ab\u000Ac\u000Dd\u000A", "[a, b, c, d, ]")]
  [TestCase("fun f(s: String): String = \"\" + s.lines()", "", "[]")]
  [TestCase("fun f(s: String): String = \"\" + listOf(1, 2).joinToString(\"+\")", "x", "1+2")]
  [TestCase("fun f(s: String): String = \"\" + Regex(\"^\").findAll(s).count()", "", "1")]
  public void AMember_IsJavas(string source, string text, string expected)
    => Assert.That(Run(source, text), Is.EqualTo(expected));

  // AgeRating's shape: a return from the lambda of a safe let, the value none wherever the function goes on.
  [TestCase("a1", "1")]
  [TestCase("a", "none")]
  public void AReturnFromASafeLet_LeavesTheFunction(string text, string expected)
    => Assert.That(Run("fun f(s: String): String {\n  Regex(\"(\\\\d)\").find(s)?.let { return it.groupValues[1] }\n  return \"none\"\n}", text), Is.EqualTo(expected));

  [Test]
  public void ARegex_IsAValue() {
    const string source = "class Rules(val words: Regex = Regex(\"\\\\w+\")) {\n  fun count(s: String): Int = words.findAll(s).count()\n}\nval rules = listOf(Regex(\"a\"), \"b\".toRegex())\nfun f(s: String): String {\n  val r: Regex = Regex(\"(\\\\d)\")\n  val m: MatchResult? = r.find(s)\n  return \"\" + Rules().count(s) + rules.count { it.containsMatchIn(s) } + m?.value\n}";
    Assert.That(Run(source, "ab 1"), Is.EqualTo("221"));
  }

  // A pattern known only when the program runs, an option outside the subset; the constructs of
  // Java's the translation leaves out or Java refuses; replacements with group references, a lambda
  // or a variable; members outside the subset.
  [TestCase("fun f(s: String) = Regex(s).matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"a\", RegexOption.MULTILINE).matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = s.toRegex().matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"(a)\\\\1\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"\\\\k<x>\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"(?<x>a)\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"(?>a)\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"(?s)a\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"(?)a\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"(?i\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"a++\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"*a\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"(?=a)*\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"a{\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"a{2,1}\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"a{2\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"(a\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"a)\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"[a\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"[]a]\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"[a[b]]\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"[a-c&&b]\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"[c-a]\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"[a-\\\\d]\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"[\\\\D]\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"[\\\\b]\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"[\\uD800]\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"\\uD83D\\uDE00\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"\\\\uD800\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"\\\\p{L}\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"\\\\Qa\\\\E\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"\\\\x{41}\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"\\\\xZ\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"\\\\0\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"\\\\G\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"a\\\\\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"[a\\\\\").matches(s)", "PLY1620")]
  [TestCase("fun f(s: String) = s.replace(Regex(\"(a)\"), \"$1\")", "PLY1620")]
  [TestCase("fun f(s: String) = s.replace(Regex(\"a\"), \"\\\\\")", "PLY1620")]
  [TestCase("fun f(s: String, t: String) = s.replace(Regex(\"a\"), t)", "PLY1620")]
  [TestCase("fun f(s: String) = Regex(\"a\").replace(s) { it.value }", "PLY1630")]
  [TestCase("fun f(s: String) = Regex(\"a\").find(s, 1)", "PLY1630")]
  [TestCase("fun f(s: String) = Regex(\"a\").split(s, 2)", "PLY1630")]
  [TestCase("fun f(s: String) = Regex(\"a\").pattern", "PLY1630")]
  [TestCase("fun f(s: String) = Regex(\"a\").find()", "PLY1630")]
  [TestCase("fun f(s: String) = Regex(\"a\").find(1)", "PLY1620")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  // MatchResult.groups and destructured (#3865), as kotlinc 2.4.21 prints them: a group's value and range, null for a
  // group without a match, the count with group 0; the values from group 1, "" for a group without a match; MediaNamer's use.
  [TestCase("fun f(s: String): String {\n  val m = Regex(\"(\\\\d+)x(\\\\d+)?\").find(s)!!\n  val g = m.groups[1]!!\n  return \"${g.value} ${g.range.first} ${g.range.last} ${m.groups[2] == null} ${m.groups.size} ${m.groups[0]!!.value}\"\n}", "ab 12x", "12 3 4 true 3 12x")]
  [TestCase("fun f(s: String): String {\n  val m2 = Regex(\"(\\\\d+):(\\\\d+)\").find(s)!!\n  val (h, mm) = m2.destructured\n  return \"${h.toInt() + mm.toInt()} ${m2.range.first}\"\n}", "t 3:45", "48 2")]
  [TestCase("fun f(s: String): String {\n  val e = Regex(\"(a)|(b)\").find(s)!!\n  val (x, y) = e.destructured\n  return \"[$x][$y] ${e.groups[1]?.value}\"\n}", "b", "[][b] null")]
  [TestCase("fun f(s: String): String {\n  val (_, b) = Regex(\"(a)(b)\").find(s)!!.destructured\n  return b\n}", "ab", "b")]
  [TestCase("fun f(s: String): String {\n  val match = Regex(\"(\\\\d+)\").find(s) ?: return \"none\"\n  val digits = match.groups[1]!!\n  return s.substring(0, match.range.first) + \"|\" + digits.value + \"|\" + s.substring(digits.range.last + 1)\n}", "Show 07 end", "Show |07| end")]
  public void TheGroupsOfAMatch_AreKotlins(string source, string text, string expected)
    => Assert.That(Run(source, text), Is.EqualTo(expected));

  // A group past the last, by index or by a name of a destructuring, throws (IndexOutOfBoundsException in Kotlin, the list's trap in the IR).
  [TestCase("fun f(s: String): String = \"\" + Regex(\"(a)\").find(s)!!.groups[3]?.value", "a")]
  [TestCase("fun f(s: String): String {\n  val (a, b) = Regex(\"(a)\").find(s)!!.destructured\n  return a + b\n}", "a")]
  public void AGroupPastTheLast_Throws(string source, string text)
    => Assert.That(Run(source, text), Does.Contain("out of range"));

  // Two groups are equal by their value and range, as the data class MatchGroup is: in ==, a list and a when
  // (kotlinc 2.4.21); the same text at another place is another group.
  [TestCase("return \"${m.groups[0] == m.groups[1]} ${m.groups[0] != m.groups[1]}\"", "aab", "true false")]
  [TestCase("return \"${m.groups[0]!! == m.groups[1]!!} ${m.groups[0]!! != m.groups[1]!!}\"", "aab", "true false")]
  [TestCase("return \"\" + (m.groups[1] == Regex(\"(a+)b\").find(s)?.let { it.groups[1] })", "aab", "true")]
  [TestCase("return \"\" + (m.groups[1] == Regex(\"b(a+)\").find(s)!!.groups[1])", "aabaa", "false")]
  [TestCase("return \"\" + listOf(m.groups[0]!!).contains(m.groups[1]!!)", "aab", "true")]
  [TestCase("return when (m.groups[0]) { m.groups[1] -> \"same\"; else -> \"other\" }", "aab", "same")]
  public void TwoGroups_AreEqualByValueAndRange(string statement, string text, string expected)
    => Assert.That(Run($"fun f(s: String): String {{\n  val m = Regex(\"(a+)\").find(s)!!\n  {statement}\n}}", text), Is.EqualTo(expected));

  // The equality is a function of the module only where two groups are compared, under a name every target can write.
  [TestCase("m.groups[0] == m.groups[1]", 1)]
  [TestCase("m.groups[0] == null", 0)]
  public void TheEqualityOfGroups_IsMadeWhereItIsUsed(string condition, int expected) {
    var module = Import($"fun f(s: String): Boolean {{\n  val m = Regex(\"(a+)\").find(s)!!\n  return {condition}\n}}");
    Assert.Multiple(() => {
      Assert.That(module.Functions.Count(function => function.Name == "kotlin_match_group_equals"), Is.EqualTo(expected));
      Assert.That(module.Functions.Select(function => function.Name), Has.None.EqualTo("MatchGroup.equals"));
    });
  }

  // The JVM makes a group anew at each read, so === tells nothing the translation keeps; the text of a group needs that of its
  // range; sets and maps of data classes are refused for every class.
  [TestCase("return \"\" + (m.groups[0] === m.groups[0])", "identity of a MatchGroup")]
  [TestCase("return \"\" + (m.groups[0]!! !== m.groups[1]!!)", "identity of a MatchGroup")]
  [TestCase("return \"\" + m.groups[0]", "text of a MatchGroup")]
  [TestCase("return \"\" + setOf(m.groups[0]!!, m.groups[1]!!).size", "equals and hashCode")]
  [TestCase("return \"\" + mapOf(m.groups[1]!! to 1)[m.groups[0]!!]", "equals and hashCode")]
  public void WhatIsNotKeptOfAGroup_IsRefused(string statement, string expected) {
    var result = KotlinFrontend.Import("Snippet.kt", $"fun f(s: String): String {{\n  val m = Regex(\"(a+)\").find(s)!!\n  {statement}\n}}");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(string.Join("\n", result.Diagnostics), Does.Contain(expected));
    });
  }

}
