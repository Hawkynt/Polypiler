using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// What a call gives where its value is read: true for <c>add</c> of a list (#4851), <c>kotlin.Unit</c> as a text and
/// a refusal elsewhere for a call that gives nothing (#4023), and no variable where nothing reads it (#4811).
/// </summary>
[TestFixture]
public sealed class KotlinUnitValuesTests {

  /// <summary>Two functions that give null for 1.</summary>
  private const string Given = "fun g(n: Int): String? = if (n > 1) \"g$n\" else null\nfun i(n: Int): Int? = if (n > 1) n else null\n";

  /// <summary>The snippets, each with what <c>f(1)</c> gives under <c>kotlinc</c> 2.4.21 on JDK 27.</summary>
  private static readonly TestCaseData[] _snippets = [
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); val r = m.run { add(7) }; return \"$r $m\" }", "true [1, 7]").SetArgDisplayNames("add: run"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); val r = with(m) { add(7) }; return \"$r $m\" }", "true [1, 7]").SetArgDisplayNames("add: with"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); val r = with(m) { this.add(7) }; return \"$r $m\" }", "true [1, 7]").SetArgDisplayNames("add: with this"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = ArrayDeque(listOf(1)); val r = m.run { add(7) }; return \"$r $m\" }", "true [1, 7]").SetArgDisplayNames("add: an ArrayDeque"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableSetOf(1); val r = m.run { add(1) }; return \"$r $m\" }", "false [1]").SetArgDisplayNames("add: a set that has it"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableSetOf(1); val r = with(m) { add(2) }; return \"$r $m\" }", "true [1, 2]").SetArgDisplayNames("add: a set that has it not"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); val r = m.let { it.add(7) }; return \"$r $m\" }", "true [1, 7]").SetArgDisplayNames("add: let"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); return if (m.run { add(7) }) \"yes $m\" else \"no $m\" }", "yes [1, 7]").SetArgDisplayNames("add: a condition"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); val r = listOf(2, 3).map { m.add(it) }; return \"$r $m\" }", "[true, true] [1, 2, 3]").SetArgDisplayNames("add: map"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); m.run { add(7) }; return \"$m\" }", "[1, 7]").SetArgDisplayNames("add: a statement"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); val r = m.add(7); return \"$r $m\" }", "true [1, 7]").SetArgDisplayNames("add: a val"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); return \"${a == 1 && m.add(7)} $m\" }", "true [1, 7]").SetArgDisplayNames("add: inside and"),
    new TestCaseData(Given + "fun h(m: MutableList<Int>): Boolean = m.add(3)\nfun f(a: Int): String { val m = mutableListOf(1); return \"${h(m)} $m\" }", "true [1, 3]").SetArgDisplayNames("add: a function of one expression"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); return \"${m.run { clear() }} $m\" }", "kotlin.Unit []").SetArgDisplayNames("unit: run of clear"),
    new TestCaseData(Given + "fun u(n: Int) { }\nfun f(a: Int): String { return a.let { u(it) }.toString() }", "kotlin.Unit").SetArgDisplayNames("unit: a toString()"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m: MutableList<Int>? = mutableListOf(1); return \"${m?.let { it.clear() }} $m\" }", "kotlin.Unit []").SetArgDisplayNames("unit: a safe let of a clear"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); val s = i(a + 1); s?.let { m.add(it) }; return \"$m\" }", "[1, 2]").SetArgDisplayNames("add: a safe let as a statement"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); val s = i(a + 1); val r = s?.let { m.add(it) }; return \"$r $m\" }", "true [1, 2]").SetArgDisplayNames("add: a safe let"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); val r = if (a == 1) m.add(2) else false; return \"$r $m\" }", "true [1, 2]").SetArgDisplayNames("add: in a branch"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); when (a) { 1 -> m.add(2); else -> m.add(3) }; return \"$m\" }", "[1, 2]").SetArgDisplayNames("add: a when statement"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); listOf(4, 5).forEach { m.add(it) }; return \"$m\" }", "[1, 4, 5]").SetArgDisplayNames("add: forEach"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); val h: (Int) -> Unit = { m.add(it) }; h(3); return \"$m\" }", "[1, 3]").SetArgDisplayNames("add: a function value of Unit"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); val h = { n: Int -> m.add(n) }; return \"${h(3)} $m\" }", "true [1, 3]").SetArgDisplayNames("add: a function value"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var s = \"\"; val m = mutableListOf(1); fun l(): MutableList<Int> { s += \"l\"; return m }; fun v(): Int { s += \"v\"; return 2 }; val r = l().add(v()); return \"$s $r $m\" }", "lv true [1, 2]").SetArgDisplayNames("add: evaluated after the list"),
  ];

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [TestCaseSource(nameof(_snippets))]
  public void TheValue_IsKotlincs(string source, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [1])), Is.EqualTo(expected));

  [TestCaseSource(nameof(_snippets))]
  public void InCSharp_TheValueIsKotlincs(string source, string expected)
    => Assert.That(GeneratedCSharp.Compile(LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content, false).Method("f").Invoke(null, [1]), Is.EqualTo(expected));

  // The C# of a statement is accepted under warnings as errors: no variable and no helper for what nothing reads (#4811).
  [TestCase("fun f(a: Int): String { var n = 0; val x: List<Int>? = if (a < 0) null else listOf(a, 2); x?.forEach { n += it }; return \"$n\" }", "3")]
  [TestCase("fun f(a: Int): String { val m = mutableListOf(1); val x: Int? = if (a < 0) null else a; x?.let { m.add(it) }; return \"$m\" }", "[1, 1]")]
  [TestCase("fun f(a: Int): String { val m = mutableMapOf(1 to 2); val x: Int? = if (a < 0) null else a; x?.let { m.put(it, 5) }; return \"$m\" }", "{1=5}")]
  public void AStatement_HasNoVariableForItsValue(string source, string expected) {
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.Multiple(() => {
      Assert.That(text, Does.Not.Contain("safe").And.Not.Contain("kotlin_add").IgnoreCase);
      Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [1]), Is.EqualTo(expected));
    });
  }

  [TestCase(Given + "\nfun f(a: Int): String { val b = StringBuilder(\"abc\"); val r = b.let { it.setLength(0) }; return \"$r\" }", "Unit as a value is outside the imported subset")]
  [TestCase(Given + "\nfun f(a: Int): String { val m = mutableListOf(1); val r = m.let { it.clear() }; return \"$r $m\" }", "Unit as a value is outside the imported subset")]
  [TestCase(Given + "fun u(n: Int) { }\nfun f(a: Int): String { val r = a.let { u(it) }; return \"$r\" }", "Unit as a value is outside the imported subset")]
  [TestCase(Given + "\nfun f(a: Int): String { val m: MutableList<Int>? = mutableListOf(1); return \"${m?.clear()} $m\" }", "the text of a safe call that gives nothing")]
  [TestCase(Given + "fun run2(h: () -> Unit) { h() }\nfun f(a: Int): String { val m: MutableList<Int>? = null; var s = \"\"; m?.clear() ?: run2 { s = \"r\" }; return s }", "the elvis operator after a safe call that gives nothing")]
  public void OutsideTheSubset_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }
}
