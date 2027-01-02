using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>The tests of a surrogate, of <c>Char</c> and of <c>java.lang.Character</c>, and <c>Character.charCount</c> (#5007). The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinSurrogatesTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("surrogate: of a Char", "fun f(a: Int): String { val s = \"a\\uD83D\\uDE00\\uD7FF\\uE000\\uDBFF\\uDC00\\uDFFF\\uD800\"; return s.map { (if (it.isHighSurrogate()) \"h\" else if (it.isLowSurrogate()) \"l\" else \"-\") + (if (Character.isSurrogate(it)) \"s\" else \"-\") }.joinToString(\" \") }", [(1, "-- hs ls -- -- hs ls ls hs")]),
    ("surrogate: Character", "fun f(a: Int): String { val s = \"a\\uD83D\\uDE00\\uD7FF\\uE000\\uDBFF\\uDC00\\uDFFF\\uD800\"; var r = \"\"; for (i in s.indices) { r += if (Character.isHighSurrogate(s[i])) \"h\" else if (Character.isLowSurrogate(s[i])) \"l\" else \"-\"; r += if (java.lang.Character.isSurrogate(s[i])) \"s\" else \"-\" }; return r }", [(1, "--hsls----hslslshs")]),
    ("surrogate: a cut", "fun cut(name: String, max: Int): String { if (name.length <= max) return name; var end = max; if (Character.isLowSurrogate(name[end])) end--; return name.substring(0, end) }\nfun f(a: Int): String = cut(\"a\\uD83D\\uDE00b\", a).length.toString()", [(1, "1"), (2, "1"), (3, "3"), (4, "4"), (9, "4")]),
    ("surrogate: references", "fun f(a: Int): String { val s = \"x\\uD83D\\uDE00\"; return \"${s.any(Char::isHighSurrogate)} ${s.filter(Char::isLowSurrogate).length}\" }", [(1, "true 1")]),
    ("surrogate: a function of the program", "fun Char.isLowSurrogate(): String = \"mine\"\nclass Character { companion object { fun isHighSurrogate(c: Char) = \"own$c\" } }\nfun f(a: Int): String = Character.isHighSurrogate('q') + 'c'.isHighSurrogate()", [(1, "ownqfalse")]),
    ("codepoint: charCount and isSupplementary", "fun f(a: Int): String = listOf(0, 65535, 65536, 0x10FFFF, -1, 0x110000).map { Character.charCount(it) }.toString()", [(1, "[1, 1, 2, 2, 1, 2]")]),
    ("surrogate: of an operand", "fun f(a: Int): String { val s = \"a\\uD83D\\uDE00\"; val n = if (!s[a].isHighSurrogate() && s[a].isLowSurrogate()) 1 else 0; return \"$n ${Character.charCount(s[a].code * a * 40)}\" }", [(0, "0 1"), (1, "0 2"), (2, "1 2")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void HalfACodePoint_IsTheJvms(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  [TestCase("fun f(a: Int): Int = Character.codePointAt(\"a\", a)", "PLY1630")]
  [TestCase("fun f(a: Int): Boolean = Character.isLowSurrogate()", "PLY1630")]
  public void AnotherMember_IsRefusedByName(string source, string message)
    => Assert.That(() => KotlinOutcomes.Import(source), Throws.InvalidOperationException.With.Message.Contains(message));

}
