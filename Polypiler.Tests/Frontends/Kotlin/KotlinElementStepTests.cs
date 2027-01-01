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
/// <c>xs[i]++</c> of a list (#4829) and the elements that may be null of <c>List(n) { … }</c> (#4785).
/// </summary>
[TestFixture]
public sealed class KotlinElementStepTests {

  /// <summary>The snippets, each with what <c>f(1)</c> gives under <c>kotlinc</c> 2.4.21 on JDK 27.</summary>
  private static readonly TestCaseData[] _snippets = [
    new TestCaseData("fun f(a: Int): String = List(3) { listOf(it, it + 1).firstOrNull { k -> k > a } }.toString()", "[null, 2, 2]").SetArgDisplayNames("List: the value of firstOrNull"),
    new TestCaseData("fun f(a: Int): String { val m = mapOf(1 to a, 2 to 5); val l = List(4) { m[it] }; return \"$l ${l.size} ${l[0] == null}\" }", "[null, 1, 5, null] 4 true").SetArgDisplayNames("List: an index of a map"),
    new TestCaseData("fun f(a: Int): String { val t = arrayOf(\"a\", \"bb\"); return List(3) { t.getOrNull(it)?.length }.toString() }", "[1, 2, null]").SetArgDisplayNames("List: a safe call"),
    new TestCaseData("fun g(n: Int): Int? = if (n > 0) n else null\n\nfun f(a: Int): String { val l = List(2) { val q = g(it + a) ?: 7; q }; var t = 0; for (x in l) t += x; return \"$l $t\" }", "[1, 2] 3").SetArgDisplayNames("List: a variable proven"),
    new TestCaseData("fun f(a: Int): String { val l = List(2) { listOf(5, 6)[it] }; return \"${l[0] + l[1]} ${List(2) { mapOf(0 to 1, 1 to a).getValue(it) }.sum()}\" }", "11 2").SetArgDisplayNames("List: not null"),
    new TestCaseData("fun f(a: Int): String { val xs = mutableListOf(a, 5); xs[0]++; ++xs[0]; xs[1]--; --xs[1]; return \"$xs\" }", "[3, 3]").SetArgDisplayNames("step: a statement"),
    new TestCaseData("fun f(a: Int): String { val xs = mutableListOf(a, 5); val p = xs[0]++; val q = ++xs[0]; val r = xs[1]--; val t = --xs[1]; return \"$p $q $r $t $xs\" }", "1 3 5 3 [3, 3]").SetArgDisplayNames("step: a value"),
    new TestCaseData("fun f(a: Int): String { val xs = mutableListOf(1, 2, 3); var i = 0; xs[i++]++; val p = xs[i++]++; val q = --xs[i--]; return \"$xs $p $q $i\" }", "[2, 3, 2] 2 2 1").SetArgDisplayNames("step: the index once"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nval xs = mutableListOf(1, 2)\nfun l(): MutableList<Int> { log += \"l\"; return xs }\n\nfun f(a: Int): String { l()[s(0)]++; val p = l()[s(0) + 1]--; return \"$xs $p $log\" }", "[2, 1] 2 l0l0").SetArgDisplayNames("step: the receiver once"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String { val xs = mutableListOf(4); return \"${xs[0] + xs[0]++ * 10 + xs[0]} ${s(xs[0]++) + xs[0]} $xs\" }", "49 56 [6]").SetArgDisplayNames("step: in an expression"),
    new TestCaseData("fun f(a: Int): String { val xs = mutableListOf(Int.MAX_VALUE); val l = mutableListOf(Long.MIN_VALUE); val b = mutableListOf(127.toByte()); xs[0]++; l[0]--; b[0]++; return \"$xs $l $b\" }", "[-2147483648] [9223372036854775807] [-128]").SetArgDisplayNames("step: wraps"),
    new TestCaseData("fun f(a: Int): String { val d = mutableListOf(1.5); d[0]++; val p = d[0]--; return \"${d[0] == 1.5} ${p == 2.5}\" }", "true true").SetArgDisplayNames("step: floating point"),
    new TestCaseData("fun f(a: Int): String { val xs = mutableListOf(1); return try { xs[a]++; \"no\" } catch (e: IndexOutOfBoundsException) { \"out $xs\" } }", "out [1]").SetArgDisplayNames("step: outside the list"),
    new TestCaseData("class C { val n = mutableListOf(0, 0); fun hit(i: Int): Int = n[i]++ }\n\nfun f(a: Int): String { val c = C(); c.hit(a); c.hit(a); c.n[0]++; return \"${c.n} ${c.hit(1)}\" }", "[1, 2] 2").SetArgDisplayNames("step: a list in a class"),
    new TestCaseData("fun f(a: Int): String { val n = mutableListOf(0, 0, 0); for (x in listOf(1, 2, 1, 0)) n[x]++; var k = 0; while (n[1]-- > 0) k++; return \"$n $k\" }", "[1, -1, 1] 2").SetArgDisplayNames("step: in a loop and a condition"),
    new TestCaseData("fun f(a: Int): String { val n = listOf(intArrayOf(1, 2), intArrayOf(3)); n[0][1]++; val p = n[1][0]++; return \"${n[0][1]} ${n[1][0]} $p\" }", "3 4 3").SetArgDisplayNames("step: an array by a list"),
    new TestCaseData("fun f(a: Int): String { val n = mutableListOf(0, 0); listOf(0, 1, 1).forEach { n[it]++ }; val r = listOf(0, 1).map { n[it]++ }; return \"$n $r\" }", "[2, 3] [1, 2]").SetArgDisplayNames("step: the last statement of a lambda"),
    new TestCaseData("fun f(a: Int): String { val b = mutableListOf((-32768).toShort()); val u = mutableListOf(0u); b[0]--; u[0]--; val p = --u[0]; return \"$b $u $p\" }", "[32767] [4294967294] 4294967294").SetArgDisplayNames("step: a short and an unsigned"),
    new TestCaseData("fun f(a: Int): String { val d = mutableListOf(1.5f); val l = mutableListOf(5L); val p = ++d[0]; val q = l[0]-- + l[0]; return \"${p == 2.5f} $q $l\" }", "true 9 [4]").SetArgDisplayNames("step: a Float and a Long as values"),
    new TestCaseData("fun f(a: Int): String { var l = mutableListOf(1, 2); val k = l; l[0.let { l = mutableListOf(5); it }]++; val p = k[k[1] - 1]++; return \"$k $l $p\" }", "[2, 3] [5] 2").SetArgDisplayNames("step: a list changed by its index"),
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

  [TestCase("fun f(a: Int): String = \"${mapOf(a)}\"", "an entry of mapOf other than 'key to value'")]
  [TestCase("fun f(a: Int): String { val m = mutableMapOf(1 to a); m[1]++; return \"$m\" }", "the step of")]
  [TestCase("fun f(a: Int): String { val l = mutableListOf(\"a\"); l[0]++; return \"$l\" }", "the step of an element of a List<String> is outside the imported subset")]
  [TestCase("fun f(a: Int): String { val l: MutableList<Int?> = mutableListOf(1); val p = l[0]++; return \"$l $p\" }", "the step of an element of")]
  [TestCase("fun f(a: Int): String { val l = mutableListOf(a.toUShort()); l[0]++; return \"$l\" }", "the step of an element of")]
  [TestCase("fun f(a: Int): String { val l = mutableListOf(1); l[0, 1]++; return \"$l\" }", "the step of an element of")]
  [TestCase("fun g(a: Int): Int = a\n\nfun f(a: Int): String = \"${g(a) in nothing}\"", "the name 'nothing' is not declared")]
  [TestCase("fun f(a: Int): String { var x = a; x += 1; return \"${x in listOf(1) + nothing}\" }", "the name 'nothing' is not declared")]
  [TestCase("fun f(a: Int): String { val l = listOf(1); var x = a; return \"${x++ in l + nothing}\" }", "the name 'nothing' is not declared")]
  [TestCase("fun f(a: Int): String { var x = a; x += 1; return \"${x + nothing in listOf(x++)}\" }", "the name 'nothing' is not declared")]
  [TestCase("fun f(a: Int): String { var x = a; x += 1; return \"${x in nothing}\" }", "the name 'nothing' is not declared")]
  [TestCase("fun f(a: Int): String { val m = mapOf(1 to a); return \"${Array(2) { m[it] }.size}\" }", "an Array of Int? is outside the imported subset")]
  [TestCase("fun g(n: Int): String? = if (n > 1) \"g$n\" else null\n\nfun f(a: Int): String = \"${List(3) { g(it) }}\"", "of nullable elements is outside the imported subset")]
  public void OutsideTheSubset_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }
}
