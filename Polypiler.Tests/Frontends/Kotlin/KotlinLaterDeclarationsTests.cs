using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Declarations used before their line in the Kotlin frontend (#2702): the <c>const val</c>s of the file
/// and the objects lowered before any other property, a field initialised by a constructor call of
/// a class declared further down typed from the call, and one initialised by a call of a method typed from the
/// method's result. What a snippet computes in the interpreter, with
/// <c>kotlinc</c>'s results, and what is refused. The fixture <c>LaterDeclarations.kt</c> holds the
/// behavior against <c>kotlinc</c> and the C# backend.
/// </summary>
[TestFixture]
public sealed class KotlinLaterDeclarationsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  private const string Ring
    = "  private class Ring(private val capacity: Int) {\n    private val items = IntArray(capacity)\n    private var count = 0\n"
    + "    fun add(v: Int) { items[count % capacity] = v; count++ }\n    fun size(): Int = minOf(count, capacity)\n  }\n";

  // Constants of an object, of the file and of a companion, private and public, used by an initializer
  // above them - on the line just after, and several lines down - and by one another.
  [TestCase("object M {\n  fun w(i: Int): Int = T[i]\n  private val T = IntArray(S * S) { it * K }\n  private const val S = 3\n  const val K = 2\n}\nfun f(a: Int): Int = M.w(a)", 8, "16")]
  [TestCase("val top = IntArray(N) { it + 1 }\nconst val N = 2\nfun f(a: Int): Int = top[a] + top.size", 1, "4")]
  [TestCase("class C {\n  companion object {\n    val all = IntArray(SIZE) { it }\n    const val SIZE = 4\n  }\n}\nfun f(a: Int): Int = C.all.size + C.all[a]", 3, "7")]
  [TestCase("object M {\n  val name = PREFIX + \"x\"\n  const val PREFIX = \"p\"\n}\nfun f(a: Int): String = M.name + a", 1, "px1")]
  [TestCase("object M {\n  val v = A + B\n  const val A = B * 2\n  const val B = 5\n}\nfun f(a: Int): Int = M.v + a", 0, "15")]
  [TestCase("object M {\n  val t = IntArray(S - 1) { it }\n  const val S = 3\n}\nfun f(a: Int): Int = M.t.size + a", 0, "2")]
  [TestCase("object M {\n  const val S = 3\n  val t = IntArray(S + 1) { it }\n}\nfun f(a: Int): Int = M.t[a]", 3, "3")]
  public void AConstant_IsSeenAboveItsLine(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A nested class, private and public, with and without arguments; one of the file declared below
  // the class; one nested in an object, named through it.
  [TestCase("class Stats(capacity: Int) {\n  private val times = Ring(capacity)\n  fun push(v: Int): Int { times.add(v); return times.size() }\n" + Ring + "}\n"
    + "fun f(a: Int): String { val s = Stats(a); return \"\" + s.push(1) + s.push(2) + s.push(3) }", 2, "122")]
  [TestCase("class A {\n  val b = B()\n  class B { val n = 7 }\n}\nfun f(a: Int): Int = A().b.n + a", 1, "8")]
  [TestCase("class A(k: Int) {\n  private val p = P(k, k + 1)\n  fun sum(): Int = p.x + p.y\n}\nclass P(val x: Int, val y: Int)\nfun f(a: Int): Int = A(a).sum()", 3, "7")]
  [TestCase("object D {\n  class P(val w: Int)\n}\nclass A(k: Int) {\n  val p = D.P(k)\n}\nfun f(a: Int): Int = A(a).p.w", 5, "5")]
  [TestCase("class A {\n  private val r = Dither.Random()\n  fun next(): Int = r.next()\n}\nobject Dither {\n  class Random {\n    private var s = 1\n    fun next(): Int { s = s * 3; return s }\n  }\n}\nfun f(a: Int): Int { val x = A(); x.next(); return x.next() + a }", 0, "9")]
  public void AClassDeclaredBelow_TypesTheField(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A field without a declared type initialised by a call of a method, which the frontend declares after the fields (#3368):
  // of a class declared above and below, of an interface, of a base class, of the class itself with and without this,
  // with a default argument, and with a result read from a plain body. kotlinc printed each value.
  [TestCase("class F { fun size(): Long = 41 }\nclass G(private val f: F) {\n  private val s = f.size()\n  fun n(): Long = s + 1\n}\nfun f(a: Int): Long = G(F()).n() + a", 0, "42")]
  [TestCase("class G(private val f: H) {\n  private var s = f.size() * 2\n  fun n(): Long { s++; return s }\n}\nclass H { fun size(): Long = 5 }\nfun f(a: Int): Long = G(H()).n() + a", 0, "11")]
  [TestCase("interface I { fun length(): Long }\nclass L : I { override fun length(): Long = 9 }\nclass G(private val f: I) {\n  private val length = f.length()\n  fun n(): Long = length\n}\nfun f(a: Int): Long = G(L()).n() + a", 0, "9")]
  [TestCase("open class B { fun size(): Int = 3 }\nclass D : B()\nclass G(d: D) { val s = d.size() }\nfun f(a: Int): Int = G(D()).s + a", 0, "3")]
  [TestCase("class G {\n  private val s = size() + this.size()\n  fun size(): Int = 4\n  fun n(): Int = s\n}\nfun f(a: Int): Int = G().n() + a", 0, "8")]
  [TestCase("class Q { fun pad(a: Int, b: Int = 10): Int = a + b }\nclass G(q: Q) { val p = q.pad(1) }\nfun f(a: Int): Int = G(Q()).p + a", 0, "11")]
  [TestCase("class G {\n  val k = name()\n  fun name() = \"k\"\n}\nfun f(a: Int): String = G().k + a", 1, "k1")]
  public void AMethodCalledByAFieldInitializer_TypesTheField(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // The result of the method is needed before it is declared: inferred from a body the frontend does not read for it,
  // or two overloads of the arguments' count with different results; no method of the name or of the count at all.
  [TestCase("class F(private val c: Int) { fun size() = c + 1 }\nclass G(f: F) { val s = f.size() }", "the result of the function 'size' is needed before it is declared")]
  [TestCase("class F {\n  fun g(a: Int): Int = a\n  fun g(a: String): String = a\n}\nclass G(f: F) { val s = f.g(1) }", "the result of the function 'g' is needed before it is declared")]
  [TestCase("class F { fun <T> g(a: T): T = a }\nclass G(f: F) { val s = f.g(1) }", "the result of the function 'g' is needed before it is declared")]
  [TestCase("class F { fun g(a: Int): Int = a }\nclass G(f: F) { val s = f.g() }", "the class 'F' has no function 'g'")]
  [TestCase("class G { val s = nothing() }", "the function 'nothing' is not declared")]
  public void AMethodWhoseResultIsNotKnownYet_IsRefused(string source, string message)
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics), Does.Contain(message));

  // A val above its line, which kotlinc rejects; a constructor call of an abstract or an enum class.
  [TestCase("object M {\n  val a = b + 1\n  val b = 2\n}\nfun f(x: Int): Int = M.a", "PLY1630")]
  [TestCase("object M {\n  var n = 3\n  val t = IntArray(n) { it }\n}", "PLY1630")]
  [TestCase("object M {\n  val t = IntArray(S / 2) { it }\n  const val S = 4\n}", "PLY1630")]
  [TestCase("object M {\n  val t = IntArray(S.toInt()) { it }\n  const val S = 4L\n}", "PLY1630")]
  [TestCase("class A {\n  val b = B()\n  abstract class B\n}", "PLY1640")]
  [TestCase("class A {\n  val b = E()\n  enum class E { X }\n}", "PLY1640")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
