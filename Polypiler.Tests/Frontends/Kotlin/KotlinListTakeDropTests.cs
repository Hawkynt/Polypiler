using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>take</c>, <c>drop</c>, <c>takeLast</c> and <c>dropLast</c> of a list and a set (#4280): a new list of the elements
/// kept, in order; a count past the size takes or drops everything, a negative one throws. The outcomes are those of
/// <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinListTakeDropTests {

  private const string All = "fun t(xs: List<Int>, n: Int): String = try { xs.take(n).joinToString(\",\") + \"/\" + xs.drop(n).joinToString(\",\") + \"/\""
    + " + xs.takeLast(n).joinToString(\",\") + \"/\" + xs.dropLast(n).joinToString(\",\") } catch (e: IllegalArgumentException) { \"iae ${e.message}\" }\n";
  private const string Once = "var calls = 0\nfun src(): List<String> { calls++; return listOf(\"a\", \"b\", \"c\") }\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", []));

  // Each count from none to past the size, a negative one, an empty list; one evaluation; a copy; a set; a chain.
  [TestCase(All + "fun f(): String = t(listOf(1, 2, 3, 4), 0)", "/1,2,3,4//1,2,3,4")]
  [TestCase(All + "fun f(): String = t(listOf(1, 2, 3, 4), 1)", "1/2,3,4/4/1,2,3")]
  [TestCase(All + "fun f(): String = t(listOf(1, 2, 3, 4), 3)", "1,2,3/4/2,3,4/1")]
  [TestCase(All + "fun f(): String = t(listOf(1, 2, 3, 4), 4)", "1,2,3,4//1,2,3,4/")]
  [TestCase(All + "fun f(): String = t(listOf(1, 2, 3, 4), 5)", "1,2,3,4//1,2,3,4/")]
  [TestCase(All + "fun f(): String = t(listOf(1, 2, 3, 4), -1)", "iae Requested element count -1 is less than zero.")]
  [TestCase(All + "fun f(): String = t(listOf(), 2)", "///")]
  [TestCase(Once + "fun f(): String = src().drop(1).joinToString() + \" \" + calls", "b, c 1")]
  [TestCase("fun f(): String { val m = mutableListOf(1, 2, 3); val d = m.drop(1); m.add(9); return d.toString() }", "[2, 3]")]
  [TestCase("fun f(): String = setOf(3, 1, 2).take(2).joinToString() + \"|\" + setOf(3, 1, 2).drop(2)", "3, 1|[2]")]
  [TestCase("fun f(): Int = listOf(\"x\", \"yy\").drop(1).first().length", "2")]
  // A set's error path and bounds; the largest and the smallest count.
  [TestCase("fun f(): String = try { setOf(1).take(-1).toString() } catch (e: IllegalArgumentException) { \"iae ${e.message}\" }", "iae Requested element count -1 is less than zero.")]
  [TestCase("fun f(): String = try { setOf(1).drop(-2).toString() } catch (e: IllegalArgumentException) { \"iae ${e.message}\" }", "iae Requested element count -2 is less than zero.")]
  [TestCase("fun f(): String = setOf(3, 1).take(0).toString() + setOf(3, 1).drop(0) + setOf(3, 1).take(3) + setOf(3, 1).drop(3)", "[][3, 1][3, 1][]")]
  [TestCase(All + "fun f(): String = t(listOf(1, 2), Int.MAX_VALUE)", "1,2//1,2/")]
  [TestCase(All + "fun f(): String = t(listOf(1, 2), Int.MIN_VALUE)", "iae Requested element count -2147483648 is less than zero.")]
  // The receiver is evaluated before the count: one the count replaces is the old one, one it changes is the changed one.
  [TestCase("var log = \"\"\nfun s(): List<Int> { log += \"s\"; return listOf(1, 2, 3) }\nfun n(): Int { log += \"n\"; return 1 }\nfun f(): String = s().drop(n()).toString() + log", "[2, 3]sn")]
  [TestCase("var g = listOf(1, 2, 3)\nfun n(): Int { g = listOf(9); return 2 }\nfun f(): String = g.take(n()).toString() + g", "[1, 2][9]")]
  [TestCase("fun f(): String { val m = mutableListOf(2, 5, 6, 7); return m.take(m.removeAt(0)).toString() + m }", "[5, 6][5, 6, 7]")]
  // Characters stay characters (#4828), null is an element, a data class compares by its value.
  [TestCase("fun f(): String { val c = listOf('a', 'b', 'c'); return \"\" + c.take(2) + c.drop(1) + c.takeLast(1) + c.dropLast(1) + setOf('x', 'y').drop(1) + c.drop(1).first() }", "[a, b][b, c][c][a, b][y]b")]
  [TestCase("fun f(): String { val x = listOf<Int?>(1, null, 3); return \"\" + x.take(2) + x.drop(1) + x.takeLast(2) + x.dropLast(2) }", "[1, null][null, 3][null, 3][1]")]
  [TestCase("data class D(val x: Int)\nfun f(): String = listOf(D(1), D(2)).take(1).toString() + (listOf(D(1), D(2)).drop(1) == listOf(D(2)))", "[D(x=1)]true")]
  // Beside the functions of a list around it: ifEmpty and minus (#4782), getOrElse (#4298), sum (#4310), chunked (#4136).
  [TestCase("fun f(): String = listOf(1, 2).drop(2).ifEmpty { listOf(9) }.toString() + (listOf(1, 2, 3, 2).drop(1) - 2) + listOf(1, 2, 3).drop(1).getOrElse(5) { it * 2 } + listOf(1, 2, 3).takeLast(2).sum() + listOf(1, 2, 3, 4).drop(1).chunked(2)", "[9][3, 2]105[[2, 3], [4]]")]
  // A receiver that may be null, and the receiver of run.
  [TestCase("fun h(x: List<Int>?): List<Int>? = x?.take(2)\nfun f(): String = \"\" + h(null) + h(listOf(1, 2, 3)) + listOf(1, 4, 9).run { drop(1) }", "null[1, 2][4, 9]")]
  // An extension the program declares is called where kotlinc calls it, a literal 1 being a Long too, and else the library's.
  [TestCase("fun List<Int>.drop(n: String): Int = n.length\nfun f(): String = \"\" + listOf(1, 2).drop(\"abc\") + listOf(1, 2).drop(1)", "3[2]")]
  [TestCase("fun List<Int>.take(n: Long): Int = -1\nfun f(): String = \"\" + listOf(1, 2).take(1) + listOf(1, 2).take(1L)", "-1-1")]
  [TestCase("fun List<Int>.take(n: Int): Int = n * size\nfun f(): String = \"\" + listOf(\"a\", \"b\").take(1)", "[a]")]
  [TestCase("fun take(n: Int): Int = -n\nfun f(): String = \"\" + take(3) + listOf(1, 2).take(1)", "-3[1]")]
  // The order of the operands (#4544, #4545, #4590), steps of an element (#4829), a sorted map (#4838) and compareTo (#4839).
  [TestCase("fun f(): String { var n = 1; val xs = listOf(1, 2, 3, 4, 5); return xs.take(n++).toString() + n + xs.drop(n++) + n + xs.takeLast(--n) + xs.dropLast(n--) + n }", "[1]2[3, 4, 5]3[4, 5][1, 2, 3]1")]
  [TestCase("fun f(): String { var n = 2; return listOf(n, n + 1, 5).take(n--).toString() + n }", "[2, 3]1")]
  [TestCase("fun f(): String { val m = mutableListOf(1, 2, 3); return m.take(m[0]++).toString() + m + m.take(++m[0]) + m.takeLast(m[1]--) + m }", "[2][2, 2, 3][3, 2, 3][1, 3][3, 1, 3]")]
  [TestCase("fun f(): String { var i = 1; val xs = listOf(1, 2, 3); return \"\" + (i++ in xs.take(i)) + i + (i in xs.take(i--)) + i + (i in xs.drop(i++)) + i }", "true2true1true2")]
  [TestCase("var t = \"\"\nfun a(): Int { t += \"a\"; return t.length }\nfun b(): Int { t += \"b\"; return 2 }\nfun src(): List<Int> { t += \"s\"; return listOf(1, 2, 3) }\nfun f(): String = \"\" + (a() in src().take(b())) + t", "falsesba")]
  [TestCase("var t = \"\"\nfun a(): Int { t += \"a\"; return t.length }\nfun b(): Int { t += \"b\"; return 2 }\nfun src(): List<Int> { t += \"s\"; return listOf(1, 2, 3) }\nfun f(): String = mapOf(a() to src().take(b()), a() + 5 to src().drop(b())).toString() + t", "{1=[1, 2], 9=[3]}asbasb")]
  [TestCase("fun f(): String { var xs = listOf(1, 2, 3); fun c(): Int { xs = listOf(4, 5); return 1 }; return xs.drop(c()).toString() + xs }", "[2, 3][4, 5]")]
  [TestCase("fun f(): String { var n = 1; val x: List<Int>? = null; val y: List<Int>? = listOf(1, 2, 3); return x?.drop(n++).toString() + n + y?.drop(n++) + n }", "null1[2, 3]2")]
  [TestCase("fun f(): String { val m = mapOf(3 to \"c\", 1 to \"a\", 2 to \"b\").toSortedMap(); return m.keys.take(1).toString() + m.values.toList().drop(1) + listOf(1, 2, 3).take(5.compareTo(3) + 1) }", "[1][b, c][1, 2]")]
  [TestCase("fun f(): String { val y = List<Int?>(4) { if (it == 1) null else it }; return y.drop(1).toString() + y.take(2) }", "[null, 2, 3][0, null]")]
  // Before and behind zipWithNext (#4278): each kind of elements, none or one left, a set and a range, pairs, a receiver that may be null.
  [TestCase("fun f(): String { val xs = listOf(1, 4, 9, 16, 25); return xs.take(3).zipWithNext { a, b -> b - a }.toString() + xs.drop(2).zipWithNext { a, b -> b - a } + xs.takeLast(2).zipWithNext { a, b -> a * b } + xs.dropLast(3).zipWithNext { a, b -> a + b } }", "[3, 5][7, 9][400][5]")]
  [TestCase("fun f(): String { val xs = listOf(1, 4, 9, 16, 25); return xs.zipWithNext { a, b -> b - a }.take(2).toString() + xs.zipWithNext { a, b -> b - a }.drop(3) + xs.zipWithNext { a, b -> b - a }.takeLast(1) + xs.zipWithNext { a, b -> b - a }.dropLast(2) }", "[3, 5][9][9][3, 5]")]
  [TestCase("fun f(): String { val xs = listOf(1, 2, 3, 4); return xs.zipWithNext().take(2).toString() + xs.take(3).zipWithNext() + xs.zipWithNext().drop(1).first().second + xs.zipWithNext().takeLast(1) }", "[(1, 2), (2, 3)][(1, 2), (2, 3)]3[(3, 4)]")]
  [TestCase("fun f(): String { val xs = listOf(1, 2, 3); return xs.take(1).zipWithNext { a, b -> a + b }.toString() + xs.take(0).zipWithNext { a, b -> a + b } + xs.drop(9).zipWithNext() + xs.take(2).zipWithNext() }", "[][][][(1, 2)]")]
  [TestCase("fun f(): String { val c = listOf('a', 'd', 'x'); return c.take(2).zipWithNext { a, b -> b - a }.toString() + c.drop(1).zipWithNext() + c.zipWithNext { a, b -> if (a > b) a else b }.takeLast(1) }", "[3][(d, x)][x]")]
  [TestCase("fun f(): String { val s = setOf(5, 1, 3, 2); return s.take(3).zipWithNext { a, b -> a - b }.toString() + s.zipWithNext().drop(2) + (1..6).zipWithNext { a, b -> a * b }.drop(2) }", "[4, -2][(3, 2)][12, 20, 30]")]
  [TestCase("fun f(): String { val x = listOf(1, 2, 3, 4); return x.zipWithNext { a, b -> if (a % 2 == 0) null else a + b }.drop(1).toString() + x.zipWithNext { a, b -> if (b > 2) b else null }.take(2) }", "[null, 7][null, 3]")]
  [TestCase("fun g(x: List<Int>?): List<Int>? = x?.take(3)?.zipWithNext { a, b -> a * b }?.drop(1)\nfun f(): String = \"\" + g(null) + g(listOf(1, 2, 3, 4))", "null[6]")]
  [TestCase("fun List<Int>.take(n: Int): Int = n * size\nfun f(): String = listOf(1, 2, 3).zipWithNext { a, b -> a + b }.take(1).toString() + listOf(\"a\", \"b\").zipWithNext().take(1)", "2[(a, b)]")]
  // One evaluation each, in the order written; a count the lambda's variable steps; take inside the lambda.
  [TestCase("var log = \"\"\nfun src(): List<Int> { log += \"s\"; return listOf(1, 2, 3, 4) }\nfun n(): Int { log += \"n\"; return 3 }\nfun m(): Int { log += \"m\"; return 1 }\nfun f(): String = src().take(n()).zipWithNext { a, b -> log += \"l\"; a + b }.drop(m()).toString() + log", "[5]snllm")]
  [TestCase("fun f(): String { var n = 2; val xs = listOf(1, 2, 3, 4); return xs.take(n++).zipWithNext { a, b -> a + b + n }.toString() + n + xs.drop(n--).zipWithNext() + n }", "[6]3[]2")]
  [TestCase("fun f(): String { val xs = listOf(3, 1, 2, 5); return xs.zipWithNext { a, b -> xs.take(a).size + xs.drop(b).size }.toString() + xs.zipWithNext { a, b -> xs.take(a).sum() - b } }", "[6, 3, 2][5, 1, -1]")]
  public void TakeAndDrop_HaveKotlinsMeaning(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  // kotlinc has no takeLast or dropLast of a set and no take of a map; a range's stay outside the subset.
  [TestCase("fun f(): String = setOf(1, 2).takeLast(1).toString()", "the member 'takeLast' of a Set<Int> is outside the imported subset")]
  [TestCase("fun f(): String = setOf(1, 2).dropLast(1).toString()", "the member 'dropLast' of a Set<Int> is outside the imported subset")]
  [TestCase("fun f(): String = mapOf(1 to 2).take(1).toString()", "the member 'take' of a Map<Int, Int> is outside the imported subset")]
  [TestCase("fun f(): String = (1..5).take(2).toString()", "the class 'IntProgression' has no function 'take'")]
  [TestCase("fun f(): String { val u: UShort = 7u; return listOf('a', 'b').take(1).toString() + u }", "a collection of Char beside a UShort is outside the imported subset")]
  public void OutsideTheSubset_IsRefusedByName(string source, string message)
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics), Does.Contain(message));

  [Test]
  public void InCSharp_TheElementsKeptAreKotlins() {
    var source = All + Once + "fun f(): String = t(listOf(1, 2, 3, 4), 1) + \"|\" + t(listOf(1, 2, 3, 4), 5) + \"|\" + t(listOf(1, 2), -1) + \"|\" + t(listOf(), 2)"
      + " + \"|\" + src().drop(1).joinToString() + \" \" + calls + \"|\" + setOf(3, 1, 2).take(2).joinToString()";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []),
      Is.EqualTo("1/2,3,4/4/1,2,3|1,2,3,4//1,2,3,4/|iae Requested element count -1 is less than zero.|///|b, c 1|3, 1"));
  }
}
