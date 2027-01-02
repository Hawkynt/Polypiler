using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>Data classes with a private property (#4587): the equality and the text, functions of the module, read it. The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinPrivateDataPropertiesTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("the reproduction", "data class PV19(private val a: Int, val b: Int)\nfun f(a: Int): String = \"${PV19(1, a) == PV19(1, 2)} ${PV19(a, 2)}\"", [(1, "false PV19(a=1, b=2)"), (2, "true PV19(a=2, b=2)")]),
    ("every property private", "data class PV20(private val a: Int, private val b: String)\nfun f(a: Int): String = \"${PV20(1, \"x$a\") == PV20(1, \"x2\")} ${PV20(a, \"q\")} ${PV20(a, \"q\") != PV20(a, \"q\")}\"", [(1, "false PV20(a=1, b=q) false"), (2, "true PV20(a=2, b=q) false")]),
    ("a data class with one in one", "data class In21(private val a: Int)\ndata class Ot21(private val i: In21, val b: Int)\nfun f(a: Int): String = \"${Ot21(In21(a), 2) == Ot21(In21(1), 2)} ${Ot21(In21(a), 2)}\"", [(1, "true Ot21(i=In21(a=1), b=2)"), (2, "false Ot21(i=In21(a=2), b=2)")]),
    ("in a list and a set", "data class PV22(private val a: Int, val b: Int)\nfun f(a: Int): String = \"${listOf(PV22(1, 2)).contains(PV22(a, 2))} ${setOf(PV22(1, 2), PV22(a, 2)).size} ${listOf(PV22(a, 1))}\"", [(1, "true 1 [PV22(a=1, b=1)]"), (2, "false 2 [PV22(a=2, b=1)]")]),
    ("as the key of a map", "data class PV23(private val a: Int, val b: Int)\nfun f(a: Int): String { val m = mutableMapOf(PV23(1, 2) to 5); m[PV23(a, 2)] = 9; return \"$m ${m[PV23(1, 2)]}\" }", [(1, "{PV23(a=1, b=2)=9} 9"), (2, "{PV23(a=1, b=2)=5, PV23(a=2, b=2)=9} 5")]),
    ("as the key of a HashSet", "data class PV24(private val a: Int, val b: Int)\nfun f(a: Int): String { val s = hashSetOf<PV24>(); for (i in 9 downTo a) s.add(PV24(i, 2)); return s.toString() }", [(1, "[PV24(a=2, b=2), PV24(a=1, b=2), PV24(a=9, b=2), PV24(a=8, b=2), PV24(a=7, b=2), PV24(a=6, b=2), PV24(a=5, b=2), PV24(a=4, b=2), PV24(a=3, b=2)]"), (5, "[PV24(a=9, b=2), PV24(a=8, b=2), PV24(a=7, b=2), PV24(a=6, b=2), PV24(a=5, b=2)]")]),
    ("copy and a component", "data class PV25(private val a: Int, val b: Int) { fun both() = a + b }\nfun f(a: Int): String { val x = PV25(a, 3); val y = x.copy(b = 7); return \"$y ${y.both()} ${x == y}\" }", [(1, "PV25(a=1, b=7) 8 false")]),
    ("a private nullable and a list", "data class PV26(private val a: Int?, private val l: List<Int>)\nfun f(a: Int): String { val n: Int? = if (a > 1) null else a; return \"${PV26(n, listOf(a))} ${PV26(n, listOf(1)) == PV26(null, listOf(1))}\" }", [(1, "PV26(a=1, l=[1]) false"), (2, "PV26(a=null, l=[2]) true")]),
    ("a private var", "data class PV27(private var a: Int, val b: Int) { fun up() { a += 1 } }\nfun f(a: Int): String { val x = PV27(a, 3); x.up(); return \"$x ${x == PV27(2, 3)}\" }", [(1, "PV27(a=2, b=3) true"), (2, "PV27(a=3, b=3) false")]),
    ("nested in a class", "class Ou28 { data class PV(private val a: Int, val b: Int); fun t(a: Int): String = \"${PV(a, 2)} ${PV(a, 2) == PV(1, 2)}\" }\nfun f(a: Int): String = Ou28().t(a)", [(1, "PV(a=1, b=2) true"), (2, "PV(a=2, b=2) false")]),
    ("a private class nested in one", "class Ou29 { private data class PV(private val a: Int, val b: Int); fun t(a: Int): String = \"${PV(a, 2)} ${PV(a, 2) == PV(1, 2)}\" }\nfun f(a: Int): String = Ou29().t(a)", [(1, "PV(a=1, b=2) true"), (2, "PV(a=2, b=2) false")]),
    ("a private property of its body", "data class PV31(val a: Int) { private val t = a * 2; fun tw() = t }\nfun f(a: Int): String = \"${PV31(a)} ${PV31(a) == PV31(1)} ${PV31(a).tw()}\"", [(1, "PV31(a=1) true 2"), (2, "PV31(a=2) false 4")]),
    ("a sealed parent", "sealed class Sh32\ndata class Ci32(private val r: Int) : Sh32()\ndata class Sq32(val w: Int) : Sh32()\nfun f(a: Int): String { val x: Sh32 = if (a > 1) Ci32(a) else Sq32(a); return \"${x is Ci32} ${Ci32(a)} ${Ci32(a) == Ci32(2)}\" }", [(1, "false Ci32(r=1) false"), (2, "true Ci32(r=2) true")]),
    ("a private enum and a Char", "enum class En33 { A, B }\ndata class PV33(private val e: En33, private val c: Char)\nfun f(a: Int): String = \"${PV33(if (a > 1) En33.B else En33.A, 'z')} ${PV33(En33.A, 'z') == PV33(En33.A, 'z')}\"", [(1, "PV33(e=A, c=z) true"), (2, "PV33(e=B, c=z) true")]),
    ("component1 of a private one inside", "data class PV34(private val a: Int, val b: Int) { fun t(): Int { val (x, y) = this; return x * 10 + y } }\nfun f(a: Int): String = \"${PV34(a, 3).t()} ${PV34(a, 3)}\"", [(1, "13 PV34(a=1, b=3)")]),
    ("a private enum of the class around", "class Ou63 { private enum class E { A, B }; private data class PV(private val e: E, val b: Int); fun t(a: Int): String = \"${PV(if (a > 1) E.B else E.A, 2)} ${PV(E.A, 2) == PV(E.A, 2)}\" }\nfun f(a: Int): String = Ou63().t(a)", [(1, "PV(e=A, b=2) true"), (2, "PV(e=B, b=2) true")]),
    ("a private class of the file", "private data class In64(private val a: Int)\nprivate data class Ot64(private val i: In64, val b: Int)\nfun f(a: Int): String = \"${Ot64(In64(a), 2) == Ot64(In64(1), 2)} ${Ot64(In64(a), 2)}\"", [(1, "true Ot64(i=In64(a=1), b=2)"), (2, "false Ot64(i=In64(a=2), b=2)")]),
    ("a private override", "interface Na65 { val n: Int }\ndata class PV65(override val n: Int, private val b: Int) : Na65\nfun f(a: Int): String { val x: Na65 = PV65(a, 2); return \"${x.n} ${PV65(a, 2)} ${PV65(a, 2) == PV65(1, 2)}\" }", [(1, "1 PV65(n=1, b=2) true"), (2, "2 PV65(n=2, b=2) false")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void TheEqualityAndTheText_ReadThePrivateProperty(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  [Test]
  public void OnlyWhatTheConstructorOfADataClassDeclares_IsTheModules() {
    var text = KotlinOutcomes.CSharp("data class D(private val a: Int) {\n  private val t = a * 2\n  fun tw() = t\n}\nclass C(private val b: Int) {\n  fun g() = b\n}\nfun f(a: Int): String = \"${D(a).tw() + C(a).g()}\"");
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("internal readonly int a;"));
      Assert.That(text, Does.Contain("private readonly int t;"));
      Assert.That(text, Does.Contain("private readonly int b;"));
    });
  }

}
