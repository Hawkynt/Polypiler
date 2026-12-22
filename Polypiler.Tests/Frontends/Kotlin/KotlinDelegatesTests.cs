using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Delegated properties in the Kotlin frontend (#2553): <c>by lazy</c> of a file, an object and a
/// class, what a snippet computes in the interpreter, and the delegates refused with the code of
/// their family. The fixture <c>Delegates.kt</c> holds the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinDelegatesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // Computed on the first read and never again: of the file, an object, a class; a block of
  // statements; a nullable value that is null; never read; the argument form lazy({ … }).
  [TestCase("var runs = 0\nval x: Int by lazy { ++runs; 40 }\nfun f(a: Int): Int = x + x + runs + a", 1, "82")]
  [TestCase("var runs = 0\nval x: Int by lazy { ++runs; 40 }\nfun f(a: Int): Int = runs + a", 1, "1")]
  [TestCase("object O {\n  var runs = 0\n  val table: IntArray by lazy {\n    runs++\n    val t = IntArray(4)\n    for (i in 0 until 4) t[i] = i * i\n    t\n  }\n}\nfun f(a: Int): Int = O.table[a] + O.table[1] + O.runs", 3, "11")]
  [TestCase("class C(val k: Int) {\n  var runs = 0\n  val twice: Int by lazy { runs++; k * 2 }\n}\nfun f(a: Int): Int {\n  val c = C(a)\n  return c.twice + c.twice + c.runs\n}", 5, "21")]
  [TestCase("var runs = 0\nval x: String? by lazy { runs++; null }\nfun f(a: Int): Int = (x ?: \"none\").length + (x ?: \"\").length + runs", 0, "5")]
  [TestCase("val x: Int by lazy({ 7 })\nfun f(a: Int): Int = x * a", 3, "21")]
  [TestCase("private val x: Long by lazy { 1L shl 40 }\nfun f(a: Int): Long = x + a", 2, "1099511627778")]
  public void LazyProperties_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // What a lazy is written out to: a val of the file or an object with a getter and no backing field,
  // computed on each read; its type declared or inferred from an expression; private or not.
  [TestCase("var n = 0\nval next: Int\n  get() {\n    n += 1\n    return n\n  }\nfun f(a: Int): Int = next + next + a", 1, "4")]
  [TestCase("val twice get() = 2 * 21\nfun f(a: Int): Int = twice + a", 1, "43")]
  [TestCase("object O {\n  var n = 5\n  val half: Int\n    get() {\n      return n / 2\n    }\n  private val third get() = n / 3\n  fun both(): Int = half + third\n}\nfun f(a: Int): Int {\n  O.n = a\n  return O.half * 10 + O.both()\n}", 9, "47")]
  public void GettersOfTheFileAndObjects_RunOnEachRead(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A lazy whose body throws stays uncomputed and runs again on the next read, as Kotlin's does.
  [Test]
  public void ALazyThatThrows_RunsAgain() {
    const string source = "var runs = 0\nval x: Int by lazy {\n  runs++\n  if (runs < 2) throw IllegalStateException(\"no\")\n  5\n}\nfun f(a: Int): Int {\n  try {\n    return x\n  } catch (e: IllegalStateException) {\n    return x * 10 + runs\n  }\n}";
    Assert.That(Run(source, 0), Is.EqualTo("52"));
  }

  [TestCase("val m = mapOf(\"x\" to 1)\nval x: Int by m", "PLY1640")]
  [TestCase("var x: Int by lazy { 1 }", "PLY1640")]
  [TestCase("val x by lazy { 1 }", "PLY1640")]
  [TestCase("val x: Int by lazy { v -> 1 }", "PLY1640")]
  [TestCase("val x: Int by lazy { return@lazy 1 }", "PLY1640")]
  [TestCase("val x: Int by lazy { val y = 1 }", "PLY1640")]
  [TestCase("class C {\n  val x: Int by lazy(1) { 1 }\n}", "PLY1640")]
  [TestCase("fun f(a: Int): Int {\n  val x: Int by lazy { a }\n  return x\n}", "PLY1600")]
  [TestCase("val x get() {\n  return 1\n}", "PLY1630")]
  [TestCase("object O {\n  private val x: Int get() = 1\n}\nfun f(a: Int): Int = O.x", "PLY1630")]
  [TestCase("object O {\n  var x: Int = 0\n    set(v) { }\n}", "PLY1640")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
