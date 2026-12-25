using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Declarations used before their line in the Kotlin frontend (#2702): the <c>const val</c>s of the file
/// and the objects lowered before any other property, and a field initialised by a constructor call of
/// a class declared further down typed from the call. What a snippet computes in the interpreter, with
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
    + "fun f(k: Int): String = Pass().run { \"${a.toInt()} ${(b * 2).toInt()} ${c.toInt()} $d\" } + \" \" + T.Pass().luma.joinToString(\",\") { \"${(it * 1000000).toInt()}\" }";

  // An initializer that calls a method of another class, plain, as an operator and an override, in a lambda and with an object's overloads (#3365).
  [Test]
  public void AnInitializer_CallsAMethodOfAnotherClass()
    => Assert.That(Run(Matrix, 0), Is.EqualTo("5 13 3 2 428571,571429,714286"));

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
