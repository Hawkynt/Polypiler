using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Local functions that assign the variables of their function in the Kotlin frontend (#2695): the
/// variables pass by reference, the body works on a copy written back on every way out. What a
/// snippet computes in the interpreter, the IR it becomes, and what is refused. The fixture
/// <c>LocalWrites.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinLocalWritesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // Each kind of assignment; two variables through two local functions as Deinterlacer has them; an
  // assignment before a throw, seen by the catch; recursion; a nullable and a string variable; a
  // local function in a lambda; one that only reads beside one that writes.
  [TestCase("fun f(a: Int): Int {\n  var n = a\n  fun bump() {\n    n += 1\n  }\n  bump()\n  return n\n}", 4, "5")]
  [TestCase("fun f(a: Int): Int {\n  var n = a\n  fun bump() {\n    n++\n  }\n  bump()\n  bump()\n  return n\n}", 4, "6")]
  [TestCase("fun f(a: Int): Int {\n  var n = a\n  fun bump() {\n    --n\n  }\n  bump()\n  return n\n}", 4, "3")]
  [TestCase("fun f(a: Int): Int {\n  var best = 255\n  var at = 0\n  fun keep(v: Int, w: Int) {\n    if (w <= best) {\n      best = w\n      at = v\n    }\n  }\n  fun pair(u: Int, v: Int) = keep(u + v, kotlin.math.abs(u - v))\n  pair(a, 3)\n  pair(1, 2)\n  return best * 1000 + at\n}", 5, "1003")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n  fun bump() {\n    n += a\n    throw IllegalStateException()\n  }\n  try {\n    bump()\n  } catch (e: IllegalStateException) {\n  }\n  return n\n}", 3, "3")]
  [TestCase("fun f(a: Int): Int {\n  var calls = 0\n  fun down(k: Int): Int {\n    calls++\n    if (k <= 0) return 0\n    return k + down(k - 1)\n  }\n  return down(a) * 100 + calls\n}", 3, "604")]
  [TestCase("fun f(a: Int): String {\n  var m: Int? = null\n  var s = \"\"\n  fun put(x: Int) {\n    m = x\n    s += x\n  }\n  put(a)\n  put(a + 1)\n  return \"$m$s\"\n}", 1, "212")]
  [TestCase("fun f(a: Int): Int {\n  var best = 0\n  listOf(a, 7, 2).forEach { v ->\n    fun keep(x: Int) {\n      if (x > best) best = x\n    }\n    keep(v)\n  }\n  return best\n}", 9, "9")]
  [TestCase("fun f(a: Int): Int {\n  var n = a\n  fun read() = n * 10\n  fun bump() {\n    n += 1\n  }\n  bump()\n  return read() + n\n}", 1, "22")]
  public void Assignments_ReachTheFunctionAround(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  /// <summary>A variable it assigns is a parameter by reference, which the call passes as the variable itself and the body copies back in a finally.</summary>
  [Test]
  public void AnAssignedVariable_PassesByReference() {
    var module = Import("fun f(a: Int): Int {\n  var n = a\n  fun bump() {\n    n += 1\n  }\n  bump()\n  return n\n}");
    var bump = module.Functions.Single(function => function.Name == "f_bump");
    var caller = module.Functions.Single(function => function.Name == "f");
    Assert.Multiple(() => {
      Assert.That(bump.Parameters.Single().Mode, Is.EqualTo(IrLocalMode.Ref));
      Assert.That(bump.Body.Statements.OfType<IrTry>().Single().Finally!.Statements.Single(), Is.InstanceOf<IrRefStore>());
      Assert.That(IrTree.Nodes(caller.Body).OfType<IrRef>().Count(), Is.EqualTo(1));
    });
  }

  // A function of the program named check or require called as a statement (#2696): local, of the
  // file, beside the library's check of a condition; the library's check before a local one is declared.
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n  fun check(j: Int): Boolean {\n    n += j\n    return n > a\n  }\n  check(2)\n  check(3)\n  return n\n}", 1, "5")]
  [TestCase("var seen = 0\nfun require(j: Int) {\n  seen += j\n}\nfun f(a: Int): Int {\n  require(a)\n  require(2)\n  return seen\n}", 1, "3")]
  [TestCase("fun f(a: Int): Int {\n  check(a > 0)\n  var n = 0\n  fun check(j: Int) {\n    n += j\n  }\n  check(a)\n  return n\n}", 4, "4")]
  public void AFunctionNamedCheck_HidesTheLibrarys(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A reference to a local function that assigns (#3759): a call through it writes the variable back as a call of its name does.
  [TestCase("fun f(a: Int): Int {\n  var n = a\n  fun bump() {\n    n++\n  }\n  val g = ::bump\n  g()\n  g()\n  return n\n}", 3, "5")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n  fun add(d: Int) {\n    n += d\n  }\n  listOf(1, a).forEach(::add)\n  return n\n}", 4, "5")]
  public void AReferenceToALocalFunctionThatAssigns_WritesBack(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // The library's check of a number; a local function in a member of a class with a default (#2709).
  [TestCase("fun f(a: Int) {\n  check(a)\n}", "PLY1610")]
  [TestCase("class C(var k: Int) {\n  fun m(): Int {\n    var n = 0\n    fun g(d: Int = 1) {\n      n = k + d\n    }\n    g()\n    return n\n  }\n}\nfun f(): Int = C(1).m()", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
