using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>List(n) { … }</c> and <c>MutableList(n) { … }</c> (#4291): the initializer's value for each index in order, the
/// size evaluated once, a negative one the JDK's <c>Illegal Capacity</c>. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinListOfSizeTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", []));

  private const string Once = "var calls = 0\nfun n(): Int { calls++; return 3 }\n";
  private const string Negative = "fun f(): String = try { List(-1) { 0 }.size.toString() } catch (e: IllegalArgumentException) { \"iae ${e.message}\" }"
    + " + \" \" + try { MutableList(-2) { 0 }.size.toString() } catch (e: IllegalArgumentException) { \"iae ${e.message}\" }";
  private const string Effects = "fun f(): String { var s = 0; val l = List(3) { s += it; s }; return \"$l $s\" }";

  // The squares; none; Booleans added; a mutable list changed; once with statements; negative sizes; an if; the order of effects.
  [TestCase("fun f(): String = List(4) { it * it }.toString()", "[0, 1, 4, 9]")]
  [TestCase("fun f(): Int = List(0) { \"x\" }.size", "0")]
  [TestCase("fun f(): String = (List(2) { false } + List(1) { true }).toString()", "[false, false, true]")]
  [TestCase("fun f(): String { val m = MutableList(3) { i -> \"v$i\" }; m.add(\"w\"); return m.toString() }", "[v0, v1, v2, w]")]
  [TestCase(Once + "fun f(): String = List(n()) { k -> val d = k * 2; d + 1 }.joinToString() + \" \" + calls", "1, 3, 5 1")]
  [TestCase(Negative, "iae Illegal Capacity: -1 iae Illegal Capacity: -2")]
  [TestCase("fun f(): String = List(3) { if (it == 1) 1.5 else 0.0 }.toString()", "[0.0, 1.5, 0.0]")]
  [TestCase(Effects, "[0, 1, 3] 3")]
  // An initializer of statements whose element type is found by a probe, after another initializer's statements in the same expression.
  [TestCase("fun f(): String { val m = 1; return List(2) { it }.toString() + \"|\" + List(2) { k -> val d = k; \"s$d\" }.joinToString() }", "[0, 1]|s0, s1")]
  [TestCase("fun f(): String { val m = 1; return \"\" + IntArray(2) { it }.size + \"|\" + Array(2) { k -> val d = k; \"s$d\" }.joinToString() }", "2|s0, s1")]
  public void AListOfSize_HasKotlinsMeaning(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  [Test]
  public void AListOfCharsBesideAUShort_IsRefusedByName() {
    var result = KotlinFrontend.Import("Snippet.kt", "typealias W = UShort\nfun f(): String = List(2) { 'a' + it }.joinToString()");
    Assert.That(string.Join("\n", System.Linq.Enumerable.Select(result.Diagnostics, diagnostic => diagnostic.Message)), Does.Contain("a list of Char beside a UShort is outside the imported subset"));
  }

  [Test]
  public void InCSharp_TheElementsAreKotlins() {
    var source = Once + Negative.Replace("fun f(", "fun g(", StringComparison.Ordinal) + "\n" + Effects.Replace("fun f(", "fun h(", StringComparison.Ordinal) + "\n"
      + "fun f(): String { val m = MutableList(3) { i -> \"v$i\" }; m.add(\"w\"); return List(4) { it * it }.toString() + \"|\" + List(0) { \"x\" }.size + \"|\" + (List(2) { false } + List(1) { true })"
      + " + \"|\" + m + \"|\" + List(n()) { k -> val d = k * 2; d + 1 }.joinToString() + \" \" + calls + \"|\" + g() + \"|\" + List(3) { if (it == 1) 1.5 else 0.0 } + \"|\" + h() }";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []),
      Is.EqualTo("[0, 1, 4, 9]|0|[false, false, true]|[v0, v1, v2, w]|1, 3, 5 1|iae Illegal Capacity: -1 iae Illegal Capacity: -2|[0.0, 1.5, 0.0]|[0, 1, 3] 3"));
  }
}
