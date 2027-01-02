using System;
using System.Globalization;
using System.Linq;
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

  private const string Classes = "open class A { open fun n() = \"A\" }\nclass B : A() { override fun n() = \"B\" }\nfun a(z: Boolean): A? = if (z) null else A()\n";
  private const string Fails = "fun g(i: Int): Int = listOf(7).getOrElse(i) { if (it < 0) return@getOrElse -it; error(\"no $it\") }\n"
    + "fun f(): String { val s = try { g(5).toString() } catch (e: IllegalStateException) { e.message }; return \"${g(0)} ${g(-6)} $s\" }";
  private const string Leaves = "fun g(l: List<Int>, i: Int): String { val v = l.getOrElse(i) { return \"none $it\" }; return \"v$v\" }\nfun f(): String = g(listOf(4), 0) + g(listOf(4), 1)";
  private const string Jumps = "fun f(): Int { val l = listOf(1, 2); var s = 0; for (k in -1..5) { if (k > 2) { val v = l.getOrElse(k) { break }; s += v }; val w = l.getOrElse(k) { continue }; s += w }; return s }";
  private const string NullVariable = "fun g(s: String?, i: Int): String? = listOf(\"a\").getOrElse(i) { s }\nfun f(): String = \"${g(null, 0)} ${g(null, 1)} ${g(\"b\", 1)}\"";
  private const string NullCall = "fun f(): String { val m = mapOf(\"k\" to 1); val l = listOf(5); return \"${l.getOrElse(1) { m[\"z\"] }} ${l.getOrElse(1) { m[\"k\"] }} ${l.getOrElse(0) { m[\"z\"] }} ${l.getOrElse(4) { m[\"z\"] } ?: 8}\" }";
  private const string SmartCast = "fun g(l: List<Int>, s: Int?): Int { if (s == null) return -1; val v: Int = l.getOrElse(1) { s }; return v + l.getOrElse(1) { s } + 1 }\nfun f(): String = \"${g(listOf(1), 4)} ${g(listOf(1, 2), 4)} ${g(listOf(), null)}\"";
  private const string NullElement = "fun f(): String { val l = listOf<Int?>(1, null); return \"${l.getOrElse(1) { 5 }} ${l.getOrElse(2) { 5 }} ${l.getOrElse(0) { 5 }}\" }";
  private const string Wider = Classes + "fun f(): String { val l = listOf(B()); val x: A = l.getOrElse(1) { A() }; return x.n() + l.getOrElse(0) { A() }.n() + l.getOrElse(1) { B() }.n() }";
  private const string WiderOrNull = Classes + "fun f(): String { val l = listOf(B()); return \"${l.getOrElse(1) { a(true) }?.n()} ${l.getOrElse(1) { a(false) }?.n()} ${l.getOrElse(0) { a(true) }?.n()}\" }";
  private const string WiderBranch = Classes + "fun g(i: Int): A = listOf(B()).getOrElse(i) { if (it > 3) A() else B() }\nfun f(): String = g(0).n() + g(1).n() + g(9).n()";
  private const string Safe = "fun g(l: List<Int>?, i: Int): Int? = l?.getOrElse(i) { it + 1 }\nfun f(): String = \"${g(null, 0)} ${g(listOf(3), 0)} ${g(listOf(3), 8)}\"";
  private const string Shifting = "fun f(): String { val l = mutableListOf(1, 2); val a = l.getOrElse(l.removeAt(1)) { 9 }; val b = l.getOrElse(1) { l.add(8); l[1] }; var i = 3; val c = l.getOrElse(i) { i = 7; it }; return \"$a $b $l $c $i\" }";
  private const string Conditional = "var c = 0\nfun g(a: Boolean): Boolean = a && emptyList<Int>().getOrElse(3) { c++; 7 } == 7\nfun f(): String = \"${g(false)} $c ${g(true)} $c\"";
  private const string Repeated = "fun f(): Int { val l = listOf(1, 2, 3); var i = 0; while (l.getOrElse(i) { 0 } != 0) i++; return i }";

  // A default that ends in an exception, leaves the function or the loop; one that may be null or is of a wider class,
  // which Kotlin gives the call; a nullable element; a safe call; an index and a default that change what they read;
  // the right side of && and the condition of a loop.
  private static readonly TestCaseData[] _defaults = [
    new TestCaseData(Fails, "7 6 no 5").SetArgDisplayNames("error"),
    new TestCaseData(Leaves, "v4none 1").SetArgDisplayNames("return"),
    new TestCaseData(Jumps, "3").SetArgDisplayNames("break and continue"),
    new TestCaseData(NullVariable, "a null b").SetArgDisplayNames("nullable variable"),
    new TestCaseData(NullCall, "null 1 5 8").SetArgDisplayNames("nullable call"),
    new TestCaseData(SmartCast, "9 5 -1").SetArgDisplayNames("smart cast"),
    new TestCaseData(NullElement, "null 5 1").SetArgDisplayNames("nullable element"),
    new TestCaseData(Wider, "ABB").SetArgDisplayNames("wider class"),
    new TestCaseData(WiderOrNull, "null A B").SetArgDisplayNames("wider class or null"),
    new TestCaseData(WiderBranch, "BBA").SetArgDisplayNames("wider class of a branch"),
    new TestCaseData(Safe, "null 3 9").SetArgDisplayNames("safe call"),
    new TestCaseData(Shifting, "9 8 [1, 8] 3 7").SetArgDisplayNames("index and default with effects"),
    new TestCaseData(Conditional, "false 0 true 1").SetArgDisplayNames("right of and"),
    new TestCaseData(Repeated, "3").SetArgDisplayNames("loop condition")
  ];

  [TestCaseSource(nameof(_defaults))]
  public void GetOrElse_ADefaultOfAnyKind_HasKotlinsMeaning(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  [TestCaseSource(nameof(_defaults))]
  public void InCSharp_ADefaultOfAnyKind_HasKotlinsMeaning(string source, string expected) {
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(Convert.ToString(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), CultureInfo.InvariantCulture), Is.EqualTo(expected));
  }

  // The scope of #4298 is a lambda behind the call; a default of another type is Kotlin's List<Any>.
  [TestCase("fun f(): Int = listOf(1).getOrElse(1, { 5 })", "PLY1620")]
  [TestCase("fun f(): String = \"\" + listOf(1).getOrElse(1) { \"x\" }", "PLY1601")]
  [TestCase("fun f(): String = \"\" + listOf(setOf(1)).getOrElse(1) { null }", "PLY1640")]
  [TestCase("fun f(): String = mapOf(1 to \"a\").getOrElse(1) { \"z\" }", "PLY1620")]
  public void GetOrElse_OutsideTheSubset_IsRefusedByName(string source, string code)
    => Assert.That(KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.Code), Has.Some.EqualTo(code));
}
