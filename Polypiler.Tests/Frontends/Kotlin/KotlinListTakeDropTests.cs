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
  public void TakeAndDrop_HaveKotlinsMeaning(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  [Test]
  public void InCSharp_TheElementsKeptAreKotlins() {
    var source = All + Once + "fun f(): String = t(listOf(1, 2, 3, 4), 1) + \"|\" + t(listOf(1, 2, 3, 4), 5) + \"|\" + t(listOf(1, 2), -1) + \"|\" + t(listOf(), 2)"
      + " + \"|\" + src().drop(1).joinToString() + \" \" + calls + \"|\" + setOf(3, 1, 2).take(2).joinToString()";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []),
      Is.EqualTo("1/2,3,4/4/1,2,3|1,2,3,4//1,2,3,4/|iae Requested element count -1 is less than zero.|///|b, c 1|3, 1"));
  }
}
