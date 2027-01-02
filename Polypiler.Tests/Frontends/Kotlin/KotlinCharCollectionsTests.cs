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
/// Lists, sets, maps, pairs, results and sequences of <c>Char</c> (#4828), a character wherever one is read back (#4597, #4546),
/// and <c>isDigit</c>, <c>isWhitespace</c>, <c>lowercaseChar</c> and <c>uppercaseChar</c>. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinCharCollectionsTests {

  /// <summary>The snippets, each with the arguments of <c>f</c> and what <c>kotlinc</c>'s code gives for them.</summary>
  private static readonly (string Source, (int Argument, string Expected)[] Calls)[] _snippets = [
    ("fun f(a: Int): String = \"\" + listOf('x', 'a' + a, '\\u00e9')", [(0, "[x, a, é]"), (2, "[x, c, é]")]),
    ("fun f(a: Int): String {\n  val xs = mutableListOf<Char>()\n  for (i in 0 until a) xs.add('a' + i)\n  return \"$xs ${xs.size} ${xs.isEmpty()}\"\n}", [(0, "[] 0 true"), (1, "[a] 1 false"), (3, "[a, b, c] 3 false")]),
    ("fun f(a: Int): String {\n  val xs: List<Char> = listOf('b', 'c', 'b')\n  return \"\" + xs[a] + xs.first() + xs.last() + xs.indexOf('c') + ('b' in xs) + xs.contains('z') + xs.getOrNull(a + 2)\n}", [(0, "bbb1truefalseb"), (1, "cbb1truefalsenull")]),
    ("fun f(a: Int): String {\n  var s = \"\"\n  for (c in listOf('q', 'r' + a)) s += c\n  for ((i, c) in listOf('q', 'r' + a).withIndex()) s += \"$i$c\"\n  return s\n}", [(1, "qs0q1s")]),
    ("fun g5(xs: List<Char>, c: Char): List<Char> = xs + c\nfun f(a: Int): String = \"\" + g5(listOf('a'), 'b' + a) + g5(emptyList(), 'z').size", [(1, "[a, c]1")]),
    ("fun f(a: Int): String {\n  val xs = listOf('c', 'A', 'b' + a)\n  return \"\" + xs.sorted() + xs.sortedDescending() + xs.maxOrNull() + xs.minOrNull() + xs.reversed()\n}", [(0, "[A, b, c][c, b, A]cA[b, A, c]"), (7, "[A, c, i][i, c, A]iA[i, A, c]")]),
    ("fun f(a: Int): String = \"\" + List(a) { 'a' + it } + listOfNotNull('c', if (a > 1) 'd' else null)", [(0, "[][c]"), (3, "[a, b, c][c, d]")]),
    ("fun f(a: Int): String = \"\" + \"abca\".map { it + a } + \"abca\".map { it.code } + \"ab\".mapIndexed { i, c -> c + i }", [(0, "[a, b, c, a][97, 98, 99, 97][a, c]"), (1, "[b, c, d, b][97, 98, 99, 97][a, c]")]),
    ("fun f(a: Int): String = \"\" + listOf(\"xy\", \"za\").map { it[a] } + listOf(\"xy\", \"za\").map { it[a] }.joinToString(\"\") + listOf(\"xy\", \"\").mapNotNull { it.firstOrNull() }", [(0, "[x, z]xz[x]"), (1, "[y, a]ya[x]")]),
    ("fun f(a: Int): String = \"\" + listOf('a', 'b', 'c').filter { it != 'a' + a } + listOf('a', 'b').map { \"<$it>\" } + listOf('a', 'b').joinToString(\"-\") + listOf('a', 'b').joinToString(\"\") { \"$it$a\" }", [(1, "[a, c][<a>, <b>]a-ba1b1")]),
    ("fun f(a: Int): String = \"\" + listOf('b', 'a', 'c').sortedBy { -it.code } + listOf(\"bx\", \"ay\").sortedBy { it[a] } + listOf('a', 'b', 'a').distinct() + listOf('a', 'b', 'a').count { it == 'a' }", [(0, "[c, b, a][ay, bx][a, b]2"), (1, "[c, b, a][bx, ay][a, b]2")]),
    ("fun f(a: Int): String = \"\" + charArrayOf('b', 'a' + a).toList() + listOf(\"ab\", \"c\").flatMap { s -> List(s.length) { s[it] } }", [(3, "[b, d][a, b, c]")]),
    ("fun f(a: Int): String {\n  val xs = mutableListOf('a', 'b', 'c')\n  xs[1] = 'x' + a\n  val gone = xs.removeAt(0)\n  xs.remove('c')\n  return \"$gone $xs \" + (xs == listOf('y')) + (xs == listOf('z'))\n}", [(1, "a [y] truefalse"), (2, "a [z] falsetrue")]),
    ("fun f(a: Int): String {\n  val xs = listOf('a', 'b' + a)\n  val c = xs[1]\n  val n = c.code + 1\n  return \"$n ${c + 1} ${xs[0] < c} ${xs[1] - xs[0]}\"\n}", [(0, "99 c true 1"), (3, "102 f true 4")]),
    ("fun f(a: Int): String = \"\" + listOf(listOf('a'), List(a) { 'b' }) + listOf<Char?>('a', null).size", [(2, "[[a], [b, b]]2")]),
    ("fun f(a: Int): String {\n  val s = setOf('a', 'b', 'a' + a)\n  return \"$s ${s.size} ${'b' in s} ${'c' in s}\"\n}", [(1, "[a, b] 2 true false"), (2, "[a, b, c] 3 true true")]),
    ("private val VOWELS17 = setOf('a', 'e', 'i', 'o', 'u')\nfun f(a: Int): String = \"banane$a\".filter { it !in VOWELS17 } + \"banane\".count { it in VOWELS17 }", [(1, "bnn13")]),
    ("fun f(a: Int): String {\n  val s = mutableSetOf<Char>()\n  val first = s.add('q')\n  val again = s.add('q' + a)\n  s.remove('z')\n  return \"$first $again $s ${s.toList()} ${s - 'q'}\"\n}", [(0, "true false [q] [q] []"), (1, "true true [q, r] [q, r] [r]")]),
    ("fun f(a: Int): String = \"\" + linkedSetOf('z', 'a', 'Q' + a, '\\u0101', '1') + setOf('b', 'a').map { it.code }", [(0, "[z, a, Q, ā, 1][98, 97]"), (5, "[z, a, V, ā, 1][98, 97]")]),
    ("fun f(a: Int): String = \"\" + listOf('c', 'a', 'c' + a).toSet() + (setOf('a', 'b') - setOf('b' - a))", [(0, "[c, a][a]"), (1, "[c, a, d][b]")]),
    ("fun f(a: Int): String {\n  val m = mapOf('a' to 1, 'b' to a, 'a' to 3)\n  return \"$m ${m['a']} ${m['z']} ${m.keys.toList()} ${m.containsKey('b')} ${m.getValue('b')}\"\n}", [(5, "{a=3, b=5} 3 null [a, b] true 5")]),
    ("fun f(a: Int): String {\n  val m = LinkedHashMap<Char, Int>()\n  for (c in \"hello$a\") m[c] = (m[c] ?: 0) + 1\n  var s = \"\"\n  for ((k, v) in m) s += \"$k$v\"\n  return s + m.map { (k, _) -> k }\n}", [(1, "h1e1l2o111[h, e, l, o, 1]")]),
    ("fun f(a: Int): String {\n  val seen = LinkedHashMap<Char, Int>()\n  listOf(\"Ab\", \"ax\", \"\", \"Bc$a\").forEachIndexed { i, t -> val c = if (t.isEmpty()) '#' else t[0]\n    if (c !in seen) seen[c] = i }\n  val l: List<Pair<Char, Int>> = seen.map { (k, v) -> k to v }\n  return \"$l ${l.first().first} ${l[1].second}\"\n}", [(1, "[(A, 0), (a, 1), (#, 2), (B, 3)] A 1")]),
    ("private val ROMAN24 = mapOf('I' to 1, 'V' to 5, 'X' to 10)\nfun f(a: Int): String {\n  var sum = 0\n  for (c in \"XVI\") sum += ROMAN24[c] ?: a\n  return \"$sum\"\n}", [(0, "16")]),
    ("fun f(a: Int): String {\n  val m = mapOf(1 to 'x', a to 'y')\n  var s = \"\" + m[1] + m[a] + m[9] + (m[9] ?: 'n') + m.values.toList()\n  for ((k, v) in m) s += \"$k$v\"\n  return s + m\n}", [(1, "yynulln[y]1y{1=y}"), (2, "xynulln[x, y]1x2y{1=x, 2=y}")]),
    ("fun f(a: Int): String {\n  val p = 'a' + a to \"x\"\n  val (c, t) = p\n  val q = Pair(1, 'z')\n  val r = Triple('u', a, 'v')\n  return \"$p ${p.first} $c$t $q ${q.second} $r ${p == ('b' to \"x\")} ${r.third + 1}\"\n}", [(0, "(a, x) a ax (1, z) z (u, 0, v) false w"), (1, "(b, x) b bx (1, z) z (u, 1, v) true w")]),
    ("fun f(a: Int): String = \"\" + mapOf('b' to 1, 'a' to a).toSortedMap()", [(0, "{a=0, b=1}"), (2, "{a=2, b=1}")]),
    ("fun f(a: Int): String = \"\" + listOf(\"ab\", \"ac\", \"b$a\").groupBy { it[0] } + listOf(\"ab\", \"ac\", \"b$a\").associateBy { it.last() } + \"abca\".groupBy { it.code % 2 } + listOf(\"ab\", \"ac\").distinctBy { it[0] }", [(1, "{a=[ab, ac], b=[b1]}{b=ab, c=ac, 1=b1}{1=[a, c, a], 0=[b]}[ab]")]),
    ("fun f(a: Int): String = \"\" + \"abc\".associateBy { it.code + a } + listOf(\"ab\", \"c$a\").associateBy({ it }, { it[0] }) + charArrayOf('a', 'b', 'a').distinctBy { it.code }", [(1, "{98=a, 99=b, 100=c}{ab=a, c1=c}[a, b]")]),
    ("fun f(a: Int): String = \"\" + mapOf(1 to \"x$a\", 2 to \"y\").map { it.value[0] } + mapOf(\"k\" to 1).mapValues { 'a' + it.value + a }", [(1, "[x, y]{k=c}")]),
    ("data class D31(val c: Char, val n: Char?)\nfun f(a: Int): String {\n  val m = mapOf(D31('a', null) to 1, D31('b', 'c') to 2)\n  return \"$m ${m[D31('b', 'b' + a)]} ${m.keys.map { it.c }} ${m.keys.mapNotNull { it.n }}\"\n}", [(0, "{D31(c=a, n=null)=1, D31(c=b, n=c)=2} null [a, b] [c]"), (1, "{D31(c=a, n=null)=1, D31(c=b, n=c)=2} 2 [a, b] [c]")]),
    ("fun f(a: Int): String = \"\" + \"ab\\ncd\".lineSequence().map { it[a] }.toList() + \"ab\\ncd\".lineSequence().map { it[a] }.first()", [(0, "[a, c]a"), (1, "[b, d]b")]),
    ("fun f(a: Int): String = \"\" + generateSequence('a') { if (it < 'a' + a) it + 1 else null }.toList() + generateSequence(1) { it + 1 }.map { 'a' + it }.first()", [(0, "[a]b"), (3, "[a, b, c, d]b")]),
    ("fun f(a: Int): String = \"\" + listOf('a', 'b', 'c').asSequence().filter { it > 'a' }.map { it + a }.toList()", [(1, "[c, d]")]),
    ("fun r35(a: Int): Result<Char> = if (a > 0) Result.success('a' + a) else Result.failure(IllegalStateException(\"no\"))\nfun f(a: Int): String = \"\" + r35(a).getOrNull() + r35(a).getOrElse { '-' } + Result.success('q').getOrThrow()", [(0, "null-q"), (1, "bbq")]),
    ("fun f(a: Int): String = \"\" + listOf(\"bx\", \"ay\", \"c$a\").sortedWith(compareBy { it[0] }) + listOf('b', 'c', 'a' + a).sortedWith(compareByDescending { it }) + compareValues('a', 'b' - a)", [(0, "[ay, bx, c0][c, b, a]-1"), (1, "[ay, bx, c1][c, b, b]0"), (2, "[ay, bx, c2][c, c, b]1")]),
    ("fun f(a: Int): String = \"\" + charArrayOf('b', 'c', 'a' + a).sortedWith(Comparator { x, y -> y - x })", [(0, "[c, b, a]"), (9, "[j, c, b]")]),
    ("data class I38(val c: Char, val n: Char?)\nfun i38(a: Int): I38? = if (a < 0) null else I38('q' + a, if (a > 0) 'n' else null)\nfun f(a: Int): String {\n  val i = i38(a)\n  val d = i?.c\n  return \"${i?.c} ${i?.n} \" + i?.c + i?.c.toString() + d + (i?.c ?: '-')\n}", [(-1, "null null nullnullnull-"), (0, "q null qqqq"), (1, "r n rrrr")]),
    ("class B39(val c: Char) { fun g(): Char = c + 1 }\nclass A39(val b: B39?)\nfun a39(a: Int): A39? = if (a < 0) null else A39(if (a > 0) B39('x') else null)\nfun f(a: Int): String = \"\" + a39(a)?.b?.c + a39(a)?.b?.g()", [(-1, "nullnull"), (0, "nullnull"), (1, "xy")]),
    ("fun f(a: Int): String = \"\" + \"abcb\".first { it > 'a' + a } + \"abcb\".last { it == 'b' } + \"abcb\".firstOrNull { it == 'd' - a } + \"abcb\".lastOrNull { it == 'z' }", [(0, "bbnullnull"), (1, "cbcnull")]),
    ("fun f(a: Int): String = \"\" + \"abcb\".maxOf { it } + \"bab\".minOf { it } + listOf(\"xa\", \"yb\").maxOf { it[a] } + \"bca\".maxByOrNull { it.code } + \"bca\".minBy { -it.code }", [(0, "caycc"), (1, "cabcc")]),
    ("private var c42 = 'a'\nobject O42 { var v = 'p' }\nfun f(a: Int): String {\n  c42 = 'a' + a\n  c42++\n  O42.v = 'p'\n  O42.v++\n  return \"\" + c42 + c42++ + ++c42 + O42.v\n}", [(0, "bbdq"), (1, "cceq")]),
    ("fun f(a: Int): String = \"\" + \"a1b22\".filter { it.isDigit() } + \"a1 \\u0665x\".count { it.isDigit() } + \"7$a\".all { it.isDigit() } + \"x1\".filter(Char::isDigit)", [(1, "1222true1"), (-1, "1222false1")]),
    ("fun f(a: Int): String {\n  var s = \"\"\n  for (i in intArrayOf(0x2f, 0x30, 0x39, 0x3a, 0x65f, 0x660, 0x669, 0x66a, 0xb2, 0x966, 0xff10, 0xff19, 0xff1a, 0xffff)) s += if (i.toChar().isDigit()) '1' else '0'\n  return s + a\n}", [(0, "011001100111000")]),
    ("fun f(a: Int): String {\n  var hash = 7\n  var n = 0\n  for (i in 0..65535) if (Char(i).isDigit()) { hash = hash * 31 + i; n++ }\n  return \"$n $hash $a\"\n}", [(0, "370 -127865408 0")]),
    ("fun f(a: Int): String {\n  var hash = 7\n  for (i in 0..65535) if (Char(i).isWhitespace()) hash = hash * 31 + i\n  return \"$hash \" + \"a b\\tc$a\".filter { !it.isWhitespace() } + \"ab\\u0085\".any { it.isWhitespace() }\n}", [(0, "-762986844 abc0false")]),
    ("fun d47(s: String): Char? = s.firstOrNull { it.isDigit() }\nfun f(a: Int): String = \"\" + d47(\"ab$a\") + d47(\"ab\")?.isDigit() + d47(\"x3\")?.isDigit() + listOf(\"3x\", \"x\").count { it[0].isDigit() }", [(4, "4nulltrue1")]),
    ("fun f(a: Int): String {\n  var lower = 7\n  var upper = 7\n  for (i in 0..0xA7CD) { lower = lower * 31 + Char(i).lowercaseChar().code; upper = upper * 31 + Char(i).uppercaseChar().code }\n  for (i in 0xA7D6..65535) { lower = lower * 31 + Char(i).lowercaseChar().code; upper = upper * 31 + Char(i).uppercaseChar().code }\n  return \"$lower $upper\"\n}", [(0, "871071042 -365252405")]),
    ("fun f(a: Int): String = \"\" + 'a'.uppercaseChar() + ('Y' + a).lowercaseChar() + '\\u00df'.uppercaseChar() + \"ab\".firstOrNull()?.uppercaseChar() + \"\".firstOrNull()?.uppercaseChar() + '[' .lowercaseChar() + \"Ab\".map { it.uppercaseChar() }", [(0, "AyßAnull[[A, B]"), (2, "A[ßAnull[[A, B]")])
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

  [TestCase("typealias W = UShort\nfun f(a: Int): Int = listOf('a', 'b').size + a", "PLY1640", "a collection of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = listOfNotNull('c', null).size + a", "PLY1640", "a collection of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int { val s: Set<Char>? = null; return a }", "PLY1640", "a collection of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = mutableListOf<Char?>().size + a", "PLY1640", "a collection of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = (\"x\" to 'a').first.length + a", "PLY1640", "a Pair of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = List(a) { 'a' }.size", "PLY1640", "a list of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = \"ab\".map { it }.size + a", "PLY1640", "a list of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = mapOf(1 to \"x$a\").map { it.value[0] }.size", "PLY1640", "a collection of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = listOf(\"ab\", \"c$a\").groupBy { it[0] }.size", "PLY1640", "a collection of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = \"ab$a\".groupBy { it.code }.size", "PLY1640", "a collection of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = \"ab$a\".associateBy { it.code }.size", "PLY1640", "a collection of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = charArrayOf('a', 'b').distinctBy { it.code }.size + a", "PLY1640", "a collection of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = listOf(\"ab\", \"c$a\").distinctBy { it[0] }.size", "PLY1640", "a collection of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = charArrayOf('a').sortedWith(Comparator { x, y -> 0 }).size + a", "PLY1640", "a collection of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = generateSequence('a') { null }.toList().size + a", "PLY1640", "a sequence of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = \"ab\".lineSequence().map { it[0] }.toList().size + a", "PLY1640", "a sequence of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): String = \"\" + Result.success('a').isSuccess", "PLY1640", "a Result of Char beside a UShort")]
  [TestCase("typealias W = UShort\nfun f(a: Int): String { val r: Result<Char>? = null; return \"$a\" }", "PLY1640", "a Result of Char beside a UShort")]
  [TestCase("fun f(a: Int): Int = hashSetOf('z', 'a' + a).first().code", "PLY1640", "of keys of the type Char")]
  [TestCase("fun f(a: Int): Boolean = ('a' + a).isLetter()", "PLY1630", "the member 'isLetter' of a Char")]
  [TestCase("fun f(a: Int): String = \"x$a\".filter(Char::isLetter)", "PLY16", "isLetter")]
  public void OutsideTheSubset_IsRefused(string source, string code, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(code).And.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  /// <summary>Beside a <c>UShort</c> a <c>Char</c> keeps its text, and a number keeps its.</summary>
  [TestCase("class K(val c: Char, val n: UShort)\nfun f(a: Int): String { val k = K('a', 98u); return \"\" + k.c + k.n + \"x1\".filter(Char::isDigit) + 'b'.isWhitespace() }", "a981false")]
  [TestCase("fun f(a: Int): String = \"\" + listOf(97u.toUShort(), a.toUShort())", "[97, 5]")]
  [TestCase("// no UShort here\nfun f(a: Int): String = \"\" + listOf('a')", "[a]")]
  public void BesideAUShort_EachKeepsItsText(string source, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [5])), Is.EqualTo(expected));

  /// <summary>A function of the program named as the library's is the program's.</summary>
  [TestCase("fun Char.isDigit(): Boolean = this == 'x'\nfun f(a: Int): String = \"x1$a\".filter { it.isDigit() }")]
  [TestCase("fun Char.isDigit(): Boolean = this == 'x'\nfun f(a: Int): String = \"x1$a\".filter(Char::isDigit)")]
  public void AnExtensionOfTheProgram_IsCalled(string source)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [5])), Is.EqualTo("x"));

}
