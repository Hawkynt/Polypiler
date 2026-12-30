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
  public void TakeAndDrop_HaveKotlinsMeaning(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  // kotlinc has no takeLast or dropLast of a set and no take of a map; a range's stay outside the subset.
  [TestCase("fun f(): String = setOf(1, 2).takeLast(1).toString()", "the member 'takeLast' of a Set<i32> is outside the imported subset")]
  [TestCase("fun f(): String = setOf(1, 2).dropLast(1).toString()", "the member 'dropLast' of a Set<i32> is outside the imported subset")]
  [TestCase("fun f(): String = mapOf(1 to 2).take(1).toString()", "the member 'take' of a Map<i32, i32> is outside the imported subset")]
  [TestCase("fun f(): String = (1..5).take(2).toString()", "the class 'IntProgression' has no function 'take'")]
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
