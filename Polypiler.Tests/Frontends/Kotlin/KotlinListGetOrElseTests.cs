using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>getOrElse</c> of a list (#4298): the element at an index inside it, else the lambda's value for the index, which
/// runs only then; the list and the index evaluated once. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinListGetOrElseTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", []));

  private const string Ends = "fun f(): String { val l = listOf(\"a\", \"b\", \"c\"); return l.getOrElse(1) { \"?\" } + l.getOrElse(3) { \"?\" } + l.getOrElse(-1) { \"n$it\" } }";
  private const string Lazy = "fun f(): String { var hits = 0; val v = listOf(1).getOrElse(0) { hits++; 9 }; return \"$v $hits\" }";
  private const string Once = "var calls = 0\nfun names(): List<String> { calls++; return listOf(\"a\", \"b\") }\n";

  // Inside, past the end and negative; the index in the default; a mutable list of Double; the lambda not run; once; empty.
  [TestCase(Ends, "b?n-1")]
  [TestCase("fun f(): Int = listOf(1, 2).getOrElse(5) { it * 10 }", "50")]
  [TestCase("fun f(): String = mutableListOf(1.5).getOrElse(0) { 0.0 }.toString()", "1.5")]
  [TestCase(Lazy, "1 0")]
  [TestCase(Once + "fun f(): String = names().getOrElse(2) { \"z$it\" } + \" \" + calls", "z2 1")]
  [TestCase("fun f(): Int = emptyList<Int>().getOrElse(0) { -it - 1 }", "-1")]
  public void GetOrElse_HasKotlinsMeaning(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  [Test]
  public void InCSharp_TheElementsAndTheDefaultsAreKotlins() {
    var source = Once + Ends.Replace("fun f(", "fun g(", StringComparison.Ordinal) + "\n" + Lazy.Replace("fun f(", "fun h(", StringComparison.Ordinal) + "\n"
      + "fun f(): String = g() + \"|\" + listOf(1, 2).getOrElse(5) { it * 10 } + \"|\" + mutableListOf(1.5).getOrElse(0) { 0.0 } + \"|\" + h()"
      + " + \"|\" + names().getOrElse(2) { \"z$it\" } + \" \" + calls + \"|\" + emptyList<Int>().getOrElse(0) { -it - 1 }";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("b?n-1|50|1.5|1 0|z2 1|-1"));
  }
}
