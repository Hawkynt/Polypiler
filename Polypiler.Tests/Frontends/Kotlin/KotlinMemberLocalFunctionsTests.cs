using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Local functions of the members of a class and branching values of array initializers in the Kotlin
/// frontend (#2709). What a snippet computes in the interpreter, with <c>kotlinc</c>'s results, and
/// what is refused. The fixture <c>MemberLocals.kt</c> holds the behavior against <c>kotlinc</c> and
/// the C# backend.
/// </summary>
[TestFixture]
public sealed class KotlinMemberLocalFunctionsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  private const string Search
    = "class Search(private val limit: Int) {\n  private fun penalty(x: Int): Int = x * 2\n  fun best(seed: Int): String {\n    var costMin = Int.MAX_VALUE\n    var at = -1\n"
    + "    fun cost(x: Int) {\n      if (x < 0 || x > limit) return\n      val c = penalty(x) + (x - seed) * (x - seed)\n      if (c < costMin) { costMin = c; at = x }\n    }\n"
    + "    for (x in -2..limit + 2) cost(x)\n    return \"\" + at + \" \" + costMin\n  }\n}\n";

  // MotionInterpolation's search: a private method, a property and the variables around, assigned;
  // an early return; an expression body; one local function calling another; no parameters; a
  // result declared and one inferred; in an object and in a companion.
  [TestCase(Search + "fun f(a: Int): String = Search(5).best(a)", 3, "2 5")]
  [TestCase(Search + "fun f(a: Int): String = Search(5).best(a)", -4, "0 16")]
  [TestCase("class S(private val limit: Int) {\n  fun twice(a: Int): Int {\n    fun double(v: Int): Int = v * 2 + limit\n    fun quad(v: Int): Int { return double(double(v)) }\n    return quad(a)\n  }\n}\nfun f(a: Int): Int = S(2).twice(a)", 3, "18")]
  [TestCase("class S {\n  fun counted(a: Int): Int {\n    var n = 0\n    fun bump() { n += a }\n    bump()\n    bump()\n    return n\n  }\n}\nfun f(a: Int): Int = S().counted(a)", 4, "8")]
  [TestCase("class S(val k: Int) {\n  fun g(a: Int): Int {\n    fun h(v: Int) = v + k\n    return h(a) * 2\n  }\n}\nfun f(a: Int): Int = S(1).g(a)", 2, "6")]
  [TestCase("class S(val k: Int) {\n  fun g(a: Int): Int {\n    fun h(v: Int): Int {\n      for (i in 0 until v) if (i * i > k) return i\n      return -1\n    }\n    return h(a)\n  }\n}\nfun f(a: Int): Int = S(5).g(a)", 9, "3")]
  [TestCase("class S(val k: Int) {\n  fun g(a: Int): Int {\n    fun h(v: Int): Int {\n      listOf(1, 2, 3).forEach { if (it == v) return it * k }\n      return 0\n    }\n    return h(a)\n  }\n}\nfun f(a: Int): Int = S(10).g(a)", 2, "20")]
  [TestCase("class C(val k: Int) {\n  fun m(): Int {\n    fun g() = k\n    return g()\n  }\n}\nfun f(a: Int): Int = C(a).m()", 1, "1")]
  [TestCase("class C(var k: Int) {\n  fun m(): Int {\n    var n = 0\n    fun g() {\n      n = k\n    }\n    g()\n    return n\n  }\n}\nfun f(a: Int): Int = C(a).m()", 5, "5")]
  [TestCase("object O {\n  private var total = 0\n  fun add(a: Int): Int {\n    fun step(v: Int) { total += v }\n    step(a)\n    step(a)\n    return total\n  }\n}\nfun f(a: Int): Int = O.add(a)", 3, "6")]
  public void ALocalFunctionOfAMember_SeesTheInstanceAndTheVariables(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // An if and a when whose branches hold statements as an array's element, its type declared and
  // inferred, in a function and a property.
  [TestCase("fun f(a: Int): String = \"\" + IntArray(4) { k -> if (k % 2 == 0) { val v = k * 3; v + a } else { k - 10 } }.toList()", 1, "[1, -9, 7, -7]")]
  [TestCase("fun f(a: Int): String = \"\" + Array(3) { i -> when (i) { 0 -> { val t = \"z\"; t + t } else -> \"q\" + (i + a) } }.toList()", 0, "[zz, q1, q2]")]
  [TestCase("fun f(a: Int): String = \"\" + LongArray(3) { if (it == a) { val x = it * 2L; x } else -1L }.toList()", 1, "[-1, 2, -1]")]
  [TestCase("class P(n: Int) {\n  val v = IntArray(n) { if (it > 0) { val d = it * it; d } else 7 }\n}\nfun f(a: Int): Int = P(3).v[a]", 2, "4")]
  public void ABranchingElement_IsAssignedInEachBranch(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // The condition of a do-while reads a val and a var of the body, one declared without its value.
  [TestCase("fun f(a: Int): Int {\n  var at = a\n  var n = 0\n  do {\n    val start = at\n    if (at > 0) at--\n    n++\n  } while (start != at)\n  return n\n}", 3, "4")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n  do {\n    var left = a - n\n    left -= 1\n    n++\n  } while (left > 0)\n  return n\n}", 3, "3")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n  do {\n    val done: Boolean\n    done = n >= a\n    n++\n  } while (!done)\n  return n\n}", 2, "3")]
  public void ADoWhileCondition_SeesTheBody(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A recursive local function, a default, a vararg, a type parameter and an extension in a member.
  [TestCase("class S {\n  fun g(a: Int): Int {\n    fun fact(n: Int): Int = if (n <= 1) 1 else n * fact(n - 1)\n    return fact(a)\n  }\n}", "PLY1630")]
  [TestCase("class S {\n  fun g(a: Int): Int {\n    fun h(n: Int = 2): Int = n\n    return h()\n  }\n}", "PLY1630")]
  [TestCase("class S {\n  fun g(a: Int): Int {\n    fun h(vararg n: Int): Int = n.size\n    return h(a, a)\n  }\n}", "PLY1630")]
  [TestCase("class S {\n  fun g(a: Int): Int {\n    fun <T> h(n: T): Int = 1\n    return h(a)\n  }\n}", "PLY1640")]
  [TestCase("class S {\n  fun g(a: Int): Int {\n    fun Int.h(): Int = this + 1\n    return a.h()\n  }\n}", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
