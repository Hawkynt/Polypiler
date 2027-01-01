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

  // A method of another class whose result is inferred, or which has overloads of different results, is declared early
  // (#3365); kotlinc printed 5 and 1x.
  [TestCase("class F(private val c: Int) { fun size() = c + 1 }\nclass G(f: F) { val s = f.size() }\nfun f(a: Int): Int = G(F(4)).s + a", 0, "5")]
  [TestCase("class F {\n  fun g(a: Int): Int = a\n  fun g(a: String): String = a\n}\nclass G(f: F) {\n  val s = f.g(1)\n  val t = f.g(\"x\")\n}\nfun f(a: Int): String = \"${G(F()).s + a}${G(F()).t}\"", 0, "1x")]
  public void AMethodOfAnotherClass_IsDeclaredEarly(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // The result of a method of the class itself is needed before it is declared: inferred from a body the frontend does not
  // read for it, generic, or two overloads of the arguments' count with different results; a generic method of another class
  // with a vararg parameter, refused by name; no method of the name or of the count at all.
  [TestCase("class G(private val c: Int) {\n  val s = size()\n  fun size() = c + 1\n}", "the result of the function 'size' is needed before it is declared")]
  [TestCase("class G {\n  val s = g(1)\n  fun g(a: Int): Int = a\n  fun g(a: String): String = a\n}", "the result of the function 'g' is needed before it is declared")]
  [TestCase("class G {\n  val s = g(1)\n  fun <T> g(a: T): T = a\n}", "the result of the function 'g' is needed before it is declared")]
  [TestCase("class F { fun <T> g(vararg a: T): Int = a.size }\nclass G(f: F) { val s = f.g(1) }", "generic function 'g'")]
  [TestCase("class F { fun g(a: Int): Int = a }\nclass G(f: F) { val s = f.g() }", "no function 'g' takes these 0 arguments")]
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


  private const string Matrix = "import java.math.BigDecimal\nimport java.math.RoundingMode\n"
    + "class M(val v: DoubleArray) {\n  operator fun get(r: Int, c: Int): Double = v[r * 3 + c]\n  fun total(): Double = v.sum()\n}\n"
    + "open class A { open fun g(): Int = 1 }\nclass B : A() { override fun g(): Int = 2 }\n"
    + "class Pass {\n  val a = M(DoubleArray(9) { it * 1.0 }).let { m -> m[1, 2] }\n  val b = M(DoubleArray(9) { it + 0.5 })[2, 0]\n  val c = M(DoubleArray(3) { 1.0 }).total()\n  val d = B().g()\n}\n"
    + "object T {\n  internal fun printed(value: Float): Float = printed(value.toDouble())\n  internal fun printed(value: Double): Float = BigDecimal(value).setScale(6, RoundingMode.HALF_EVEN).toFloat()\n"
    + "  class Pass {\n    val luma = M(DoubleArray(9) { it / 7.0 }).let { m -> FloatArray(3) { printed(m[1, it]) } }\n  }\n}\n"
    + "fun f(k: Int): String = Pass().let { p -> \"${p.a.toInt()} ${(p.b * 2).toInt()} ${p.c.toInt()} ${p.d}\" } + \" \" + T.Pass().luma.joinToString(\",\") { \"${(it * 1000000).toInt()}\" }";

  // An initializer that calls a method of another class, plain, as an operator and an override, in a lambda and with an object's overloads (#3365).
  [Test]
  public void AnInitializer_CallsAMethodOfAnotherClass()
    => Assert.That(Run(Matrix, 0), Is.EqualTo("5 13 3 2 428571,571429,714286"));

  private const string Nested = "import java.math.BigDecimal\nimport java.math.RoundingMode\nobject O {\n"
    + "  internal fun printed(value: Float): Float = printed(value.toDouble())\n  internal fun printed(value: Double): Float = BigDecimal(value).setScale(6, RoundingMode.HALF_EVEN).toFloat()\n"
    + "  class P(val v: FloatArray) {\n    companion object {\n      val A = P(floatArrayOf(0.25f, 0.5f, 0.125f))\n    }\n  }\n"
    + "  class Mx(val m: FloatArray) {\n    operator fun get(r: Int, c: Int) = m[r * 3 + c]\n  }\n"
    + "  fun make(p: P): Mx = Mx(FloatArray(9) { p.v[it % 3] / (it / 3 + 3) })\n"
    + "  class Pass(val k: Int) {\n    val luma = make(P.A).let { m -> FloatArray(3) { printed(m[1, it]) } }\n  }\n}\n"
    + "fun f(a: Int): String = O.Pass(a).luma.joinToString(\",\") { \"${(it * 1000000).toInt()}\" }";

  // A class nested in an object, whose initializer calls the object's function for a nested class and its operator with an
  // inferred result, as ToneMap.Pass.luma does (#3365); kotlinc printed 62500,125000,31250.
  [Test]
  public void ANestedInitializer_CallsTheObjectsFunctionAndANestedOperator()
    => Assert.That(Run(Nested, 0), Is.EqualTo("62500,125000,31250"));

  // A class declared after the one whose initializer calls it.
  [Test]
  public void AClassDeclaredLater_IsCalledAsWell()
    => Assert.That(Run("class P {\n  val x = Q(3).twice()\n}\nclass Q(val n: Int) {\n  fun twice(): Int = n * 2\n}\nfun f(a: Int): Int = P().x + a", 1), Is.EqualTo("7"));

  // A method declared early with a parameter of a type outside the subset is refused once.
  [Test]
  public void ARefusedMethod_IsReportedOnce() {
    var result = KotlinFrontend.Import("Snippet.kt", "class Q {\n  fun g(x: Thread): Int = 1\n  fun h(): Int = 2\n}\nclass P {\n  val x = Q().g(Thread())\n}\nfun f(a: Int): Int = a");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Count(diagnostic => diagnostic.Message.Contains("Thread")), Is.LessThanOrEqualTo(2), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
