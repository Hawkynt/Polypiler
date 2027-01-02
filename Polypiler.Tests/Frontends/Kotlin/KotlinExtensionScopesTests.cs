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
/// Where the extensions of an object are in scope (#4519), and the receivers a name in a lambda with one sees (#4518).
/// </summary>
[TestFixture]
public sealed class KotlinExtensionScopesTests {

  /// <summary>The snippets, each with what <c>f(1)</c> gives under <c>kotlinc</c> 2.4.21 on JDK 27.</summary>
  private static readonly TestCaseData[] _snippets = [
    new TestCaseData("object O { fun List<Int>.first(): Int = 77; fun g(): Int = listOf(3, 1).first() }\n\nfun f(a: Int): String = \"${listOf(3, a).first()} ${O.g()}\"", "3 77").SetArgDisplayNames("scope: an extension of an object outside it"),
    new TestCaseData("import O.first\nobject O { fun List<Int>.first(): Int = 77 }\n\nfun f(a: Int): String = \"${listOf(3, a).first()}\"", "77").SetArgDisplayNames("scope: an import names it"),
    new TestCaseData("class C(val n: Int) {\n  fun g(): Int = listOf(3, 1).first()\n  companion object { fun List<Int>.first(): Int = n2(size); fun n2(x: Int): Int = x + 50; fun h(): Int = listOf(1).first() }\n}\n\nfun f(a: Int): String = \"${C(a).g()} ${C.h()} ${listOf(3, a).first()}\"", "52 51 3").SetArgDisplayNames("scope: a companion"),
    new TestCaseData("object O {\n  fun Int.twice(): Int = this * 2\n  class N(val n: Int) { fun g(): Int = n.twice() }\n  object M { fun g(): Int = 5.twice() }\n}\nfun Int.twice(): Int = this * 200\n\nfun f(a: Int): String = \"${O.N(a).g()} ${O.M.g()} ${a.twice()}\"", "2 10 200").SetArgDisplayNames("scope: a class and an object nested in the object"),
    new TestCaseData("object O { val String.last: Int get() = length; fun g(): Int = \"abc\".last }\nval String.last: Int get() = -1\n\nfun f(a: Int): String = \"${O.g()} ${\"abc\".last}\"", "3 -1").SetArgDisplayNames("scope: an extension property"),
    new TestCaseData("import O.wide\nobject O { val String.wide: Int get() = length * 2 }\n\nfun f(a: Int): String = \"${\"abc\".wide}\"", "6").SetArgDisplayNames("scope: an import of a property"),
    new TestCaseData("open class A\nobject O : A() { fun List<Int>.first(): Int = 77 }\n\nfun f(a: Int): String = O.run { \"${listOf(3, a).first()}\" } + listOf(4, a).first()", "774").SetArgDisplayNames("scope: with the object"),
    new TestCaseData("open class A { companion object { fun Int.up(): Int = this + 1 } }\nclass B : A() { fun g(x: Int): Int = x.up() }\n\nfun f(a: Int): String = \"${B().g(a)}\"", "2").SetArgDisplayNames("scope: a companion of a base class"),
    new TestCaseData("object O { fun Int.t(): Int = this + 1; fun g(): Int = 1.t() }\nobject Q { fun Int.t(): Int = this + 2; fun g(): Int = 1.t() }\n\nfun f(a: Int): String = \"${O.g()} ${Q.g()}\"", "2 3").SetArgDisplayNames("scope: two objects with one name"),
    new TestCaseData("open class A(val k: Int) { fun Int.t(): Int = this + k }\nobject O : A(7) { fun g(): Int = 1.t() }\n\nfun f(a: Int): String = \"${O.g()}\"", "8").SetArgDisplayNames("scope: an object that extends a class with extensions"),
    new TestCaseData("open class A\nobject O : A() { val b = 9; fun Int.t(): Int = this + b }\nfun O.go(x: Int): Int = x.t()\n\nfun f(a: Int): String = \"${O.go(a)}\"", "10").SetArgDisplayNames("scope: an extension with a receiver of the object"),
    new TestCaseData("class T(val z: Int)\nclass R(val q: Int)\nval q = 1000\nfun use(t: T, b: T.() -> Int): Int = t.b()\nfun R.g(): Int = use(T(1)) { z + q }\n\nfun f(a: Int): String = \"${R(a + 4).g()}\"", "6").SetArgDisplayNames("receiver: a property of the extension's"),
    new TestCaseData("class T(val z: Int)\nclass R(val q: Int) { fun h(): Int = q * 10 }\nfun h(): Int = -1\nfun R.e(): Int = q + 7\nfun use(t: T, b: T.() -> Int): Int = t.b()\nfun R.g(): Int = use(T(1)) { z + h() + e() }\n\nfun f(a: Int): String = \"${R(a).g()}\"", "19").SetArgDisplayNames("receiver: a call of the extension's"),
    new TestCaseData("class T(val z: Int)\nfun use(t: T, b: T.() -> Int): Int = t.b()\nclass C(val k: Int) { fun g(): Int = use(T(1)) { z + k + m() }; fun m(): Int = 100 }\nval k = 5000\n\nfun f(a: Int): String = \"${C(a + 1).g()}\"", "103").SetArgDisplayNames("receiver: a method of a class"),
    new TestCaseData("class T(val z: Int, val w: Int)\nclass U(val z: Int, val v: Int)\nval v = -1\nval w = -2\nfun ut(t: T, b: T.() -> Int): Int = t.b()\nfun uu(u: U, b: U.() -> Int): Int = u.b()\n\nfun f(a: Int): String = \"${ut(T(1, 20)) { uu(U(300, 4000)) { z + w + v } + z }}\"", "4321").SetArgDisplayNames("receiver: one in another, the innermost"),
    new TestCaseData("class T(val z: Int)\nclass R(val q: Int)\nfun use(t: T, b: T.() -> Int): Int = t.b()\nfun R.g(): Int = use(T(1)) { this.z + q }\n\nfun f(a: Int): String = \"${R(a + 4).g()}\"", "6").SetArgDisplayNames("receiver: this and its labels"),
    new TestCaseData("val length = -5\nval size = -6\nfun use(t: List<Int>, b: List<Int>.() -> Int): Int = t.b()\nfun String.g(): Int = use(listOf(1, 2)) { size * 100 + length }\n\nfun f(a: Int): String = \"${\"abc\".g()}\"", "203").SetArgDisplayNames("receiver: a text and a list"),
    new TestCaseData("class T(val z: Int)\nclass R(val q: Int)\nfun use(t: T, b: T.() -> Int): Int = t.b()\nval k = -1\nclass C(val k: Int) { val q = -7; fun R.g(): Int = use(T(1)) { z + q * 10 + k * 100 }; fun go(): Int = R(5).g() }\n\nfun f(a: Int): String = \"${C(a + 1).go()}\"", "251").SetArgDisplayNames("receiver: an extension in a class"),
    new TestCaseData("class T(var z: Int)\nclass R(var q: Int) { fun add(n: Int) { q += n } }\nvar q = 0\nfun add(n: Int) { q -= n }\nfun use(t: T, b: T.() -> Unit) { t.b(); t.b() }\nfun R.g() { use(T(1)) { z++; add(z) } }\n\nfun f(a: Int): String { val r = R(a); r.g(); return \"${r.q} $q\" }", "6 0").SetArgDisplayNames("receiver: a lambda that writes"),
    new TestCaseData("class T(val z: Int)\nclass R(val q: Int)\nfun use(t: T, b: T.() -> Int): Int = t.b()\nfun R.g(): Int { val q = 3; val z = 40; return use(T(1)) { z + q } }\n\nfun f(a: Int): String = \"${R(a + 4).g()}\"", "43").SetArgDisplayNames("receiver: a local wins"),
    new TestCaseData("import O.t\nobject O { fun Int.t(): Int = 1 }\nobject Q { fun Int.t(): Int = 2; fun g(): Int = 5.t() }\nfun Int.t(): Int = 3\n\nfun f(a: Int): String = \"${a.t()} ${Q.g()}\"", "1 2").SetArgDisplayNames("scope: an import before the file, an object before the import"),
    new TestCaseData("import O.N.Companion.t\nobject O { class N { companion object { fun Int.t(): Int = this + 1 } } }\n\nfun f(a: Int): String = \"${a.t()}\"", "2").SetArgDisplayNames("scope: an import of a companion"),
    new TestCaseData("object O { fun Int.t(): Int = this + 7; fun g(): List<Int> = listOf(1, 2).map { it.t() } }\n\nfun f(a: Int): String = \"${O.g()}\"", "[8, 9]").SetArgDisplayNames("scope: a lambda in an object"),
    new TestCaseData("class T(val z: Int)\nclass U(val y: Int)\nclass R(val q: Int)\nval q = -1\nval z = -2\nfun ut(t: T, b: T.() -> Int): Int = t.b()\nfun uu(u: U, b: U.() -> Int): Int = u.b()\nfun R.g(): Int = ut(T(10)) { uu(U(200)) { y + z + q } }\n\nfun f(a: Int): String = \"${R(a).g()}\"", "211").SetArgDisplayNames("receiver: two nested in an extension"),
    new TestCaseData("class T(val z: Int)\nclass U(val y: Int)\nclass R(val q: Int)\nval q = -1\nval z = -2\nfun ut(t: T, b: T.() -> Int): Int = t.b()\nfun R.g(): Int = ut(T(10)) { U(200).run { y + z + q } }\n\nfun f(a: Int): String = \"${R(a).g()}\"", "211").SetArgDisplayNames("receiver: run inside the lambda"),
    new TestCaseData("class C(val k: Int) { fun Int.e(a: Int = k): Int = this * 100 + k * 10 + a; fun g(o: C): String = \"${1.e()} ${o.run { 1.e() }} ${with(o) { 1.e(0) }}\" }\nfun use(c: C, b: C.() -> Int): Int = c.b()\nfun C.h(o: C): Int = use(o) { 2.e() }\n\nfun f(a: Int): String = \"${C(a).g(C(a + 1))} ${C(a).h(C(7))} ${C(a).run { C(8).run { 3.e() } }}\"", "111 122 120 277 388").SetArgDisplayNames("receiver: the instance an extension of a class is called with"),
    new TestCaseData("fun Int.e(): Int = -1\nclass C(val k: Int) { fun Int.e(): Int = this + k }\n\nfun f(a: Int): String = \"${C(a + 1).run { 5.e() }} ${5.e()} ${with(C(9)) { listOf(1, 2).map { it.e() } }}\"", "7 -1 [10, 11]").SetArgDisplayNames("receiver: an extension of an instance before the file's"),
    new TestCaseData("class T(var z: Int)\nclass R(var q: Int)\nvar q = 0\nfun use(t: T, b: T.() -> Unit) { t.b() }\nfun R.g() { use(T(1)) { q += z; q++ } }\n\nfun f(a: Int): String { val r = R(a); r.g(); return \"$q ${r.q}\" }", "0 3").SetArgDisplayNames("receiver: an assignment to a property of the extension's"),
    new TestCaseData("class U { val a = 1 }\nclass V { val b = 2 }\nclass R { val c = 3\n  fun u(f: U.() -> Int): Int = f(U())\n  fun v(f: V.() -> Int): Int = f(V())\n  fun g(): Int = u { v { b + c } } }\n\nfun f(a: Int): String = \"${R().g()}\"", "5").SetArgDisplayNames("receiver: two lambdas in a class, a name of the class"),
    new TestCaseData("class U { val a = 1 }\nclass V { val b = 2 }\nclass R { val a = 3\n  fun u(f: U.() -> Int): Int = f(U())\n  fun v(f: V.() -> Int): Int = f(V())\n  fun g(): Int = u { v { b + a } } }\n\nfun f(a: Int): String = \"${R().g()}\"", "3").SetArgDisplayNames("receiver: two lambdas in a class, a name of both"),
    new TestCaseData("class U { val a = 1 }\nclass V { val b = 2 }\nclass R { val c = 3\n  fun u(f: U.() -> Int): Int = f(U())\n  fun v(f: V.() -> Int): Int = f(V())\n  fun g(): Int = V().e(); fun V.e(): Int = u { c } }\n\nfun f(a: Int): String = \"${R().g()}\"", "3").SetArgDisplayNames("receiver: a lambda in an extension in a class, a name of the class"),
    new TestCaseData("class R(val r: Int)\nclass T(val z: Int)\nclass C { val q = 1000; fun use(t: T, b: T.() -> Int): Int = t.b(); fun R.a(): Int = use(T(1)) { z + q + r }; fun go(): Int = R(20).a() }\n\nfun f(a: Int): String = \"${C().go()}\"", "1021").SetArgDisplayNames("receiver: a lambda in an extension of another class"),
    new TestCaseData("class T(val z: Int)\nclass R(val r: Int)\nclass C(val k: Int) { fun use(t: T, b: T.() -> Int): Int = t.b(); fun m(): Int = k * 10; fun Int.tw(): Int = this * k; fun R.a(): Int = use(T(1)) { z + m() + r.tw() + listOf(1, 2).sumOf { it + z + k } }; fun go(): Int = R(20).a() }\n\nfun f(a: Int): String = \"${C(a + 2).go()}\"", "102").SetArgDisplayNames("receiver: a call of the class around an extension"),
    new TestCaseData("class C(val k: Int) { fun Int.e(): Int = this + k; fun g(): String = buildString { append(1.e()); listOf(5).run { append(size.e()) } } }\nclass D(val k: Int)\n\nfun f(a: Int): String = C(a).g() + C(a + 1).run { D(50).run { k + 1.e() } }", "2253").SetArgDisplayNames("receiver: receivers of other types around an extension call"),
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

  [TestCase("object O { fun Int.tw(): Int = 1 }\n\nfun f(a: Int): String = \"${a.tw()}\"", "the member 'tw' of an Int")]
  [TestCase("import O.nothing\nimport Q.tw\nobject O { fun Int.tw(): Int = 1 }\n\nfun f(a: Int): String = \"${a.tw()}\"", "the member 'tw' of an Int")]
  [TestCase("object O { fun Int.t(): Int = 1; fun Int.t(): Int = 2 }\n\nfun f(a: Int): String = \"$a\"", "the extension 'Int.t' is declared twice")]
  public void OutsideTheSubset_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }
}
