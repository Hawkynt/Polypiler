using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Operator functions in the Kotlin frontend (#2388): what a snippet computes in the interpreter, and
/// the uses outside the subset refused with the code of their family. The fixture
/// <c>Operators.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinOperatorsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Grid = "class G(val w: Int) {\n  val a = IntArray(16)\n  operator fun get(x: Int, y: Int): Int = a[y * w + x]\n  operator fun set(x: Int, y: Int, v: Int) {\n    a[y * w + x] = v\n  }\n}\n";
  private const string Cells = "class C {\n  val a = IntArray(4)\n  operator fun get(i: Int): Int = a[i]\n  operator fun set(i: Int, v: Int) {\n    a[i] = v\n  }\n}\n";
  private const string Vector = "class V(val x: Int, val y: Int) {\n  operator fun plus(o: V): V = V(x + o.x, y + o.y)\n  operator fun minus(o: V): V = V(x - o.x, y - o.y)\n  operator fun times(k: Int): V = V(x * k, y * k)\n  operator fun div(k: Int): V = V(x / k, y / k)\n  operator fun rem(k: Int): V = V(x % k, y % k)\n  operator fun unaryMinus(): V = V(-x, -y)\n  operator fun unaryPlus(): V = this\n  operator fun inc(): V = V(x + 1, y + 1)\n  operator fun dec(): V = V(x - 1, y - 1)\n  operator fun compareTo(o: V): Int = (x + y) - (o.x + o.y)\n  operator fun contains(k: Int): Boolean = k == x || k == y\n  operator fun invoke(k: Int): Int = x * k + y\n  operator fun not(): Boolean = x == 0 && y == 0\n}\n";

  // Indexing through get and set, with one index and with several.
  [TestCase(Grid + "fun f(a: Int): Int { val g = G(4)\n  g[1, 2] = a\n  return g[1, 2] + g[0, 0] }", 7, "7")]
  [TestCase(Grid + "fun f(a: Int): Int { val g = G(4)\n  g[a, 1] = 5\n  g[a, 1] += 3\n  g[a, 1] *= 2\n  return g[a, 1] }", 2, "16")]
  [TestCase(Grid + "fun f(a: Int): Int { val g = G(4)\n  g[3, 3,] = a\n  return g[3, 3] }", 9, "9")]
  [TestCase(Cells + "fun f(a: Int): Int { val g = C()\n  var n = 0\n  g[n++] += 5\n  return g[0] * 10 + n }", 0, "51")]
  [TestCase(Cells + "fun f(a: Int): Int { val g = C()\n  g[1] = a\n  val before = g[1]++\n  val after = ++g[1]\n  return before * 100 + after * 10 + g[1] }", 4, "466")]
  [TestCase(Cells + "fun f(a: Int): Int { val g = C()\n  g[2] = a\n  g[2]--\n  --g[2]\n  return g[2] }", 4, "2")]
  // Arithmetic, unary operators, compound assignment, steps of a variable.
  [TestCase(Vector + "fun f(a: Int): Int { val v = V(a, 2) + V(1, 1) * 3 - V(1, 0)\n  return v.x * 100 + v.y }", 5, "705")]
  [TestCase(Vector + "fun f(a: Int): Int { val v = V(a, 9) / 2 % 3\n  return v.x * 10 + v.y }", 8, "11")]
  [TestCase(Vector + "fun f(a: Int): Int { val v = -V(a, 2) + +V(1, 1)\n  return v.x * 10 + v.y }", 3, "-21")]
  [TestCase(Vector + "fun f(a: Int): Int { var v = V(a, 1)\n  v += V(1, 1)\n  v *= 2\n  return v.x * 10 + v.y }", 2, "64")]
  [TestCase(Vector + "fun f(a: Int): Int { var v = V(a, 0)\n  val old = v++\n  val new = ++v\n  v--\n  return old.x * 100 + new.x * 10 + v.x }", 1, "132")]
  // Comparison through compareTo, in through contains, a call through invoke, ! through not.
  [TestCase(Vector + "fun f(a: Int): String = \"${V(a, 0) < V(1, 1)} ${V(a, 0) <= V(1, 1)} ${V(a, 0) > V(1, 1)} ${V(a, 0) >= V(1, 1)}\"", 2, "false true false true")]
  [TestCase(Vector + "fun f(a: Int): String = \"${a in V(1, 2)} ${a !in V(1, 2)}\"", 2, "true false")]
  [TestCase(Vector + "fun f(a: Int): Int { val v = V(2, 3)\n  return v(a) }", 5, "13")]
  [TestCase(Vector + "fun f(a: Int): Int = V(a, 1)(10)", 2, "21")]
  [TestCase(Vector + "fun f(a: Int): Boolean = !V(a, 0)", 0, "true")]
  [TestCase(Vector + "fun f(a: Int): Boolean = !(a > 0)", 1, "false")]
  // plusAssign of a val, a class without one assigned a + b.
  [TestCase("class Acc {\n  var total = 0\n  operator fun plusAssign(k: Int) {\n    total += k\n  }\n}\nfun f(a: Int): Int { val acc = Acc()\n  acc += a\n  acc += 2\n  return acc.total }", 5, "7")]
  // An operator of an interface, implemented by a class.
  [TestCase("interface Sized {\n  operator fun get(i: Int): Int\n}\nclass Twice : Sized {\n  override operator fun get(i: Int): Int = i * 2\n}\nfun f(a: Int): Int { val s: Sized = Twice()\n  return s[a] }", 4, "8")]
  // Ranges stay ranges; a trailing lambda is an argument of invoke.
  [TestCase(Vector + "fun f(a: Int): String = \"${a in 1..<5} ${a in 1 until 5}\"", 4, "true true")]
  [TestCase("class F {\n  operator fun invoke(g: () -> Int): Int = g() + 1\n}\nfun f(a: Int): Int { val h = F()\n  return h { a } }", 4, "5")]
  public void Operators_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("class V(val x: Int) {\n  fun plus(o: V): V = V(x + o.x)\n}\nfun f(): Int = (V(1) + V(2)).x", "PLY1630")]
  [TestCase("class G {\n  fun get(i: Int): Int = i\n}\nfun f(): Int = G()[1]", "PLY1630")]
  [TestCase("class V(val x: Int) {\n  operator fun plus(o: V): V = V(x + o.x)\n  operator fun plus(o: Int): V = V(x + o)\n}\nfun f(): Int = (V(1) + 2).x", "PLY1630")]
  [TestCase("class V(val x: Int) {\n  operator fun compareTo(o: V): Long = 0L\n}\nfun f(): Boolean = V(1) < V(2)", "PLY1630")]
  [TestCase("class V(val x: Int)\nfun f(): Int = (-V(1)).x", "PLY1630")]
  [TestCase("class V(val x: Int)\nfun f(): Boolean = !V(1)", "PLY1630")]
  [TestCase("class V(val x: Int)\nfun f() { var v = V(1)\n  v++ }", "PLY1630")]
  [TestCase("class V(val x: Int)\nfun f(): Int { val v = V(1)\n  return v(2) }", "PLY1630")]
  [TestCase("class G {\n  operator fun set(i: Int, v: Int) { }\n}\nfun f() { G()[0] *= 2 }", "PLY1630")]
  [TestCase("class G {\n  operator fun get(i: Int): Int = i\n}\nfun f() { G()[0]++ }", "PLY1630")]
  [TestCase("class G {\n  operator fun get(i: Int): String = \"\"\n  operator fun set(i: Int, v: String) { }\n}\nfun f() { G()[0]++ }", "PLY1601")]
  [TestCase("fun f(a: IntArray): Int = a[0, 1]", "PLY1620")]
  [TestCase("fun f(a: IntArray) { a[0, 1] = 2 }", "PLY1620")]
  [TestCase("class G {\n  operator fun get(x: Int, y: Int): Int = x\n}\nfun f(): Int = G()[1]", "PLY1620")]
  [TestCase("class V(val x: Int)\nfun f(): Int { val v = V(1)\n  return (v and v).x }", "PLY1601")]
  [TestCase(Vector + "fun f(): Int { val v = V(1, 2)\n  return v(1, 2) }", "PLY1630")]
  [TestCase("fun f(): Boolean = !nothing", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  [Test]
  public void AnIndexOfAClass_IsACallOfItsGet() {
    var module = Import(Grid + "fun f(g: G): Int = g[1, 2]");
    var f = module.Functions.Single(function => function.Name == "f");
    Assert.That(IrTree.Nodes(f.Body).OfType<IrMethodCall>().Single().Method.Name, Is.EqualTo("get"));
  }

}
