using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Destructuring <c>for</c> loops in the Kotlin frontend (#2541): what a snippet computes in the
/// interpreter, and the loops outside the subset refused with the code of their family. The fixture
/// <c>DestructuringLoops.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinDestructuringLoopsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Size = "data class Size(val w: Int, val h: Int)\n";

  // Pairs, triples and data classes in a list; _ skips a component.
  [TestCase("fun f(a: Int): Int { var s = 0\n  for ((x, y) in listOf(1 to a, 3 to 4)) s += x * y\n  return s }", 2, "14")]
  [TestCase("fun f(a: Int): Int { var s = 0\n  for ((x, y, z) in listOf(Triple(1, 2, a))) s += x * 100 + y * 10 + z\n  return s }", 3, "123")]
  [TestCase(Size + "fun f(a: Int): Int { var s = 0\n  for ((w, h) in listOf(Size(a, 2), Size(3, 4))) s += w * h\n  return s }", 5, "22")]
  [TestCase(Size + "fun f(a: Int): Int { var s = 0\n  for ((w, _) in mutableListOf(Size(a, 2), Size(3, 4))) s += w\n  return s }", 5, "8")]
  [TestCase(Size + "fun f(a: Int): Int { var s = 0\n  for ((_, h) in listOf(Size(1, a), Size(3, 4))) s += h\n  return s }", 5, "9")]
  [TestCase("fun f(a: Int): Int { var s = 0\n  for ((x) in listOf(a to 1, 2 to 3)) s += x\n  return s }", 4, "6")]
  [TestCase("fun f(a: Int): Int { var s = 0\n  for ((x: Int, y: Int,) in listOf(1 to a)) s += x + y\n  return s }", 4, "5")]
  [TestCase("fun f(a: Int): Int { var s = 0\n  for ((x, y) in listOf<Pair<Int, Int>>()) s += x + y\n  return s + a }", 4, "4")]
  // withIndex of a list, an array and a string; the index alone, the element alone.
  [TestCase("fun f(a: Int): Int { var s = 0\n  for ((i, x) in listOf(5, a).withIndex()) s += i * 10 + x\n  return s }", 7, "22")]
  [TestCase("fun f(a: Int): Int { var s = 0\n  for ((i, x) in intArrayOf(a, 2, 3).withIndex()) s += i * x\n  return s }", 7, "8")]
  [TestCase("fun f(a: Int): String { var s = \"\"\n  for ((i, c) in \"ab\".withIndex()) s += \"$i$c\"\n  return s + a }", 1, "0a1b1")]
  [TestCase("fun f(a: Int): Int { var s = 0\n  for ((i) in listOf(1, 2, a).withIndex()) s += i\n  return s }", 7, "3")]
  [TestCase("fun f(a: Int): Int { var s = 0\n  for ((_, x) in listOf(1, a).withIndex()) s += x\n  return s }", 7, "8")]
  [TestCase("fun f(a: Int): Int { var s = 0\n  for ((_, _) in listOf(1, a).withIndex()) s += 1\n  return s }", 7, "2")]
  // withIndex iterates the object it was called on, whatever the body assigns to the variable.
  [TestCase("fun f(a: Int): Int { var xs = listOf(1, 2, 3)\n  var s = 0\n  for ((i, x) in xs.withIndex()) {\n    xs = listOf(a)\n    s += x\n  }\n  return s }", 9, "6")]
  // The entries of a map in order; the key alone, the value alone, neither.
  [TestCase("fun f(a: Int): String { var s = \"\"\n  for ((k, v) in mapOf(\"a\" to a, \"b\" to 2)) s += k + v\n  return s }", 1, "a1b2")]
  [TestCase("fun f(a: Int): Int { val m = mutableMapOf(1 to 10, a to 20)\n  var s = 0\n  for ((k) in m) s += k\n  return s }", 3, "4")]
  [TestCase("fun f(a: Int): Int { var s = 0\n  for ((_, v) in mapOf(1 to 10, 2 to a)) s += v\n  return s }", 3, "13")]
  [TestCase("fun f(a: Int): Int { var s = 0\n  for ((_, _) in mapOf(1 to 10, 2 to a)) s += 1\n  return s }", 3, "2")]
  // Labels, break and continue; a name of the loop beside an outer one of the same name.
  [TestCase("fun f(a: Int): Int { var s = 0\n  outer@ for ((i, x) in listOf(1, 2, 3).withIndex()) {\n    for ((y, z) in listOf(1 to 1, 2 to 2)) {\n      if (y == a) continue@outer\n      if (x == 3) break@outer\n      s += i + x + z\n    }\n  }\n  return s }", 2, "6")]
  [TestCase("fun f(a: Int): Int { val element = a\n  var s = 0\n  for ((x, y) in listOf(1 to 2)) s += x + y + element\n  return s }", 4, "7")]
  // A lambda captures the names of its iteration.
  [TestCase("fun f(a: Int): Int { var g: () -> Int = { 0 }\n  for ((i, x) in listOf(a, 20).withIndex()) if (i == 0) g = { i + x }\n  return g() }", 10, "10")]
  // Destructured parameters of a lambda: pairs, a data class, _, a declared type and a plain parameter beside one.
  [TestCase("fun f(a: Int): Int = listOf(1 to a, 3 to 4).sumOf { (x, y) -> x * y }", 2, "14")]
  [TestCase("fun f(a: Int): Int { val best = listOf(1 to a, 5 to 4).lastOrNull { (x, y) -> x < y } ?: return -1\n  return best.first }", 2, "1")]
  [TestCase("fun f(a: Int): Int { val best = listOf(1 to a, 5 to 4).lastOrNull { (x, y) -> x < y } ?: return -1\n  return best.first }", 0, "-1")]
  [TestCase(Size + "fun f(a: Int): Int = listOf(Size(a, 2), Size(3, 4)).map { (w, h) -> w * h }.sumOf { it }", 5, "22")]
  [TestCase("fun f(a: Int): Int { var s = 0\n  listOf(\"ab\" to a, \"c\" to 2).forEach { (k, v) -> s += k.length * v }\n  return s }", 3, "8")]
  [TestCase("fun f(a: Int): Int = listOf(1 to a, 3 to 4).sumOf { (_, y) -> y }", 2, "6")]
  [TestCase("fun f(a: Int): Int { var s = 0\n  listOf(1 to a, 2 to 2).forEachIndexed { i, (x, y) -> s += i * 100 + x * y }\n  return s }", 3, "107")]
  [TestCase("fun f(a: Int): Int { val g: (Pair<Int, Int>) -> Int = { (x: Int, y) -> x - y }\n  return g(a to 1) }", 5, "4")]
  // A lambda whose body starts with a parenthesized expression has no destructured parameter.
  [TestCase("fun f(a: Int): Int = listOf(a, 2).sumOf { (it + 1) * 2 }", 3, "14")]
  [TestCase("fun f(a: Int): Int = listOf(a, 2).sumOf { (it) }", 3, "5")]
  public void DestructuringLoops_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f() { for ((a, b, c) in listOf(1 to 2)) { } }", "PLY1630")]
  [TestCase("fun f() { for ((a, b, c) in listOf(1).withIndex()) { } }", "PLY1630")]
  [TestCase("fun f() { for ((a, b, c) in mapOf(1 to 2)) { } }", "PLY1630")]
  [TestCase("fun f(s: Set<Int>) { for ((i, x) in s.withIndex()) { } }", "PLY1610")]
  [TestCase("fun f() { for ((a, b) in listOf(1, 2)) { } }", "PLY1640")]
  [TestCase("fun f() { for ((a, b) in 1..2) { } }", "PLY1640")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  [Test]
  public void AMapLoop_IsOneLoopOverTheEntries() {
    var module = Import("fun f(m: Map<Int, Int>): Int { var s = 0\n  for ((k, v) in m) s += k * v\n  return s }");
    var loop = IrBodies.Statements(module.Functions.Single(function => function.Name == "f").Body).OfType<IrForEachCollection>().Single();
    Assert.Multiple(() => {
      Assert.That(loop.Element?.Name, Is.EqualTo("k"));
      Assert.That(loop.Value?.Name, Is.EqualTo("v"));
    });
  }

}
