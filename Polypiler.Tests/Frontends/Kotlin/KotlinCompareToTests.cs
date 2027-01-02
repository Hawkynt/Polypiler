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
/// <c>compareTo</c> of numbers, characters, truth values and entries of an enum (#4839): the sign Kotlin gives, in the
/// type the two are compared in, the receiver read before the argument.
/// </summary>
[TestFixture]
public sealed class KotlinCompareToTests {

  /// <summary>The snippets, each with what <c>f(1)</c> gives under <c>kotlinc</c> 2.4.21 on JDK 27.</summary>
  private static readonly TestCaseData[] _snippets = [
    new TestCaseData("fun f(a: Int): String = \"${a.compareTo(2)} ${a.compareTo(1)} ${a.compareTo(-7)} ${Int.MIN_VALUE.compareTo(Int.MAX_VALUE)} ${Int.MAX_VALUE.compareTo(Int.MIN_VALUE)}\"", "-1 0 1 -1 1").SetArgDisplayNames("compareTo of Int"),
    new TestCaseData("fun f(a: Int): String = \"${a.toLong().compareTo(5L)} ${a.compareTo(5000000000L)} ${5000000000L.compareTo(a)} ${a.compareTo(1L)} ${a.compareTo(1.5)} ${2.5.compareTo(a)} ${a.toFloat().compareTo(1.0)}\"", "-1 -1 1 0 -1 1 0").SetArgDisplayNames("compareTo of Long and mixed"),
    new TestCaseData("fun f(a: Int): String { val b: Byte = -5; val c: Byte = 100; val s: Short = 300; return \"${b.compareTo(c)} ${c.compareTo(b)} ${s.compareTo(b)} ${b.compareTo(s)} ${s.compareTo(s)} ${b.compareTo(a)}\" }", "-1 1 1 -1 0 -1").SetArgDisplayNames("compareTo of Byte and Short"),
    new TestCaseData("fun f(a: Int): String { val n = Double.NaN; val z = -0.0; return \"${n.compareTo(1.0)} ${1.0.compareTo(n)} ${n.compareTo(n)} ${z.compareTo(0.0)} ${0.0.compareTo(z)} ${1.5.compareTo(1.5)} ${1.5f.compareTo(2.5f)} ${Float.NaN.compareTo(1f)}\" }", "1 -1 0 -1 1 0 -1 1").SetArgDisplayNames("compareTo of Double"),
    new TestCaseData("fun f(a: Int): String = \"${4000000000u.compareTo(1u)} ${1u.compareTo(4000000000u)} ${ULong.MAX_VALUE.compareTo(1uL)} ${200.toUByte().compareTo(100.toUByte())}\"", "1 -1 1 1").SetArgDisplayNames("compareTo of unsigned"),
    new TestCaseData("enum class E { A, B, C }\n\nfun f(a: Int): String = \"${true.compareTo(false)} ${false.compareTo(true)} ${(a == 1).compareTo(true)} ${E.A.compareTo(E.C)} ${E.C.compareTo(E.A)} ${E.B.compareTo(E.B)}\"", "1 -1 0 -2 2 0").SetArgDisplayNames("compareTo of Boolean and an enum"),
    new TestCaseData("fun g(p: String, q: String): Int = p.length.compareTo(q.length).takeIf { it != 0 } ?: p.compareTo(q)\n\nfun f(a: Int): String = \"${g(\"ab\", \"b\")} ${g(\"a\", \"bb\")} ${g(\"a\", \"b\")} ${g(\"a\", \"a\")}\"", "1 -1 -1 0").SetArgDisplayNames("compareTo with takeIf"),
    new TestCaseData("var n = 0\nfun s(x: Int): Int { n = n * 10 + x; return x }\n\nfun f(a: Int): String { var x = 3; return \"${s(1).compareTo(s(2))} $n ${x.compareTo(x++)} ${x.compareTo(--x)}\" }", "-1 12 0 1").SetArgDisplayNames("compareTo in order"),
    new TestCaseData("fun f(a: Int): String = \"${'a'.compareTo('d')} ${'d'.compareTo('a')} ${\"xy\"[0].compareTo('x')}\"", "-1 1 0").SetArgDisplayNames("compareTo of Char"),
    new TestCaseData("fun g(x: Int?): Int? = x?.compareTo(4)\n\nfun f(a: Int): String = \"${g(a)} ${g(null)} ${g(9)}\"", "-1 null 1").SetArgDisplayNames("compareTo of a nullable"),
    new TestCaseData("var n = 1\nfun s(x: Int): Int { n += x; return n }\n\nfun f(a: Int): String { var x = 3; val l = mutableListOf(5); return \"${s(x).compareTo(x++)} ${(x + 1).compareTo(x++)} ${l[0].compareTo(7.also { l[0] = 9 })} ${s(1).compareTo(s(1).also { n = 0 })} $x $n\" }", "1 1 -1 -1 5 0").SetArgDisplayNames("operands held"),
    new TestCaseData("fun f(a: Int): String { val b: Byte = 5; val u: UByte = 200u; return \"${b.compareTo(5)} ${b.compareTo(6L)} ${u.compareTo(7u)} ${u.compareTo(300uL)} ${1.compareTo(b)} ${1L.compareTo(a)} ${1f.compareTo(a)} ${16777217.compareTo(16777216f)}\" }", "0 -1 1 -1 -1 0 0 0").SetArgDisplayNames("narrow and literals"),
    new TestCaseData("var n = 0\nfun k(): Int { n += 10; return 3 }\nfun h(x: Int?): String = \"${x?.compareTo(k())} $n \"\nfun w(a: Int): Boolean = a > 0 && a.compareTo(k()) > 0\n\nfun f(a: Int): String = h(null) + h(5) + w(-a) + n + w(4) + n", "null 0 1 10 false10true20").SetArgDisplayNames("the argument of a null receiver")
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

  [TestCase("fun f(a: Int): String = \"${a.compareTo('a')}\"", "which Kotlin does not have")]
  [TestCase("fun f(a: Int): String = \"${'a'.compareTo(a)}\"", "which Kotlin does not have")]
  [TestCase("fun f(a: Int): String = \"${a.compareTo(2u)}\"", "which Kotlin does not have")]
  [TestCase("fun f(a: Int): String = \"${true.compareTo(a)}\"", "which Kotlin does not have")]
  [TestCase("enum class E { A }\n\nfun f(a: Int): String = \"${a.compareTo(E.A)}\"", "which Kotlin does not have")]
  public void OutsideTheSubset_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
