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
/// Exception handling in the Kotlin frontend (#2368): <c>try</c>, <c>catch</c>, <c>finally</c> and
/// <c>runCatching</c>, what a snippet computes in the interpreter, and the uses outside the subset
/// refused with the code of their family. The fixture <c>Exceptions.kt</c> holds the behavior against
/// <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinExceptionsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Shapes = "interface S\nclass Q(val s: Int) : S\nclass R(val w: Int) : S\n";

  // try as a value: the body's, or the catch clause's that ran.
  [TestCase("fun f(a: Int): Int = try { 10 / a } catch (e: ArithmeticException) { -1 }", 2, "5")]
  [TestCase("fun f(a: Int): Int = try { 10 / a } catch (e: ArithmeticException) { -1 }", 0, "-1")]
  [TestCase("fun f(a: Int): Int { val x = try { 10 / a } catch (e: Exception) { -2 }\n  return x }", 0, "-2")]
  [TestCase("fun f(a: Int): Int { var x = 0\n  x = try { 10 / a } catch (e: Throwable) { -3 }\n  return x }", 0, "-3")]
  [TestCase("fun g(x: Int, y: Int): Int = x * 10 + y\nfun f(a: Int): Int = g(a, try { 10 / a } catch (e: ArithmeticException) { 7 })", 0, "7")]
  [TestCase("fun g(x: Int, y: Int): Int = x * 10 + y\nfun f(a: Int): Int = g(a, try { 10 / a } catch (e: ArithmeticException) { 7 })", 5, "52")]
  [TestCase("fun f(a: Int): Int = listOf(1, 0, 2).sumOf { try { 10 / it } catch (e: ArithmeticException) { a } }", 100, "115")]
  [TestCase("fun f(a: Int): String { val x = try { 10 / a } catch (e: ArithmeticException) { null }\n  return \"$x\" }", 0, "null")]
  [TestCase("fun f(a: Int): String { val x = try { 10 / a } catch (e: ArithmeticException) { null }\n  return \"$x\" }", 2, "5")]
  [TestCase("fun f(a: Int): Int { val x = try {\n  val t = a * 2\n  t + 1\n} catch (e: Exception) {\n  val u = 4\n  u\n}\n  return x }", 3, "7")]
  // The clause that selects the exception: the first, by Kotlin's classes, not by the IR's.
  [TestCase("fun f(a: Int): Int = try { if (a < 0) throw NumberFormatException(\"n\") else a } catch (e: IllegalArgumentException) { -2 }", -1, "-2")]
  [TestCase("fun f(a: Int): Int = try { \"abc\".substring(a).length } catch (e: IllegalArgumentException) { -1 } catch (e: IndexOutOfBoundsException) { -2 }", 5, "-2")]
  [TestCase("fun f(a: Int): Int = try { try { \"abc\".substring(a).length } catch (e: IllegalArgumentException) { -1 } } catch (e: Exception) { -3 }", 5, "-3")]
  [TestCase("fun f(a: Int): Int = try { try { throw UnsupportedOperationException(\"u\") } catch (e: IllegalStateException) { 1 } } catch (e: UnsupportedOperationException) { 2 }", 0, "2")]
  [TestCase("fun f(a: Int): Int = try { error(\"x\") } catch (e: UnsupportedOperationException) { 1 } catch (e: IllegalStateException) { 2 }", 0, "2")]
  [TestCase("fun f(a: Int): Int = try { 10 / a } catch (e: Exception) { 1 } catch (e: ArithmeticException) { 2 }", 0, "1")]
  [TestCase("fun f(a: Int): Int { val s: String? = if (a > 0) \"x\" else null\n  return try { s!!.length } catch (e: NullPointerException) { -1 } }", 0, "-1")]
  [TestCase("fun f(a: Int): Int = try { listOf(1).filter { it > a }.first() } catch (e: NoSuchElementException) { -1 }", 1, "-1")]
  [TestCase(Shapes + "fun f(a: Int): Int { val s: S = R(a)\n  return try { (s as Q).s } catch (e: ClassCastException) { -1 } }", 1, "-1")]
  [TestCase("fun f(a: Int): Int = try { require(a > 0)\n  a } catch (e: IllegalArgumentException) { -1 }", 0, "-1")]
  [TestCase("fun f(a: Int): Int = try { intArrayOf(1, 2)[a] } catch (e: IndexOutOfBoundsException) { -1 }", 2, "-1")]
  [TestCase("fun f(a: Int): Int = try { try { 10 / a } catch (e: ArithmeticException) { throw e } } catch (e: Exception) { -4 }", 0, "-4")]
  [TestCase("fun f(a: Int): Int = try { 10 / a } catch (e: ArithmeticException) { try { 10 / (a + 1) } catch (e: ArithmeticException) { -5 } }", 0, "10")]
  // The message of an exception.
  [TestCase("fun f(a: Int): String = try { throw IllegalStateException(\"boom\") } catch (e: IllegalStateException) { e.message ?: \"none\" }", 0, "boom")]
  [TestCase("fun f(a: Int): Int = try { error(\"four\") } catch (e: Exception) { e.message?.length ?: 0 }", 0, "4")]
  // finally runs on every way out and does not change the value.
  [TestCase("fun f(a: Int): Int { var n = 0\n  try { n = 1\n  throw IllegalStateException(\"x\") } catch (e: IllegalStateException) { n += 10 } finally { n += 100 }\n  return n }", 0, "111")]
  [TestCase("fun f(a: Int): Int { var n = 0\n  try { n = 1 } catch (e: IllegalStateException) { n += 10 } finally { n += 100 }\n  return n }", 0, "101")]
  [TestCase("fun f(a: Int): Int { var n = 0\n  val x = try { 5 } finally { n = 7 }\n  return x + n }", 0, "12")]
  [TestCase("class B { var n = 0 }\nfun g(b: B): Int { try { return 1 } finally { b.n = 5 } }\nfun f(a: Int): Int { val b = B()\n  return g(b) * 10 + b.n }", 0, "15")]
  [TestCase("fun f(a: Int): Int { var n = 0\n  for (i in 0 until 5) { try { if (i == a) break } finally { n++ } }\n  return n }", 2, "3")]
  [TestCase("fun f(a: Int): Int { var n = 0\n  try { for (i in 0 until 3) { n += i } } finally { for (j in 0 until 2) { if (j == a) break\n  n += 10 } }\n  return n }", 1, "13")]
  [TestCase("class B { var n = 0 }\nfun g(b: B, a: Int): Int = try { 10 / a } finally { b.n = 9 }\nfun f(a: Int): Int { val b = B()\n  return try { g(b, a) } catch (e: ArithmeticException) { b.n } }", 0, "9")]
  // runCatching and what follows it.
  [TestCase("fun f(a: Int): Int = runCatching { 10 / a }.getOrNull() ?: -1", 0, "-1")]
  [TestCase("fun f(a: Int): Int = runCatching { 10 / a }.getOrNull() ?: -1", 5, "2")]
  [TestCase("fun f(a: Int): Int = runCatching { 10 / a }.getOrDefault(7)", 0, "7")]
  [TestCase("fun f(a: Int): Int { val d = 8\n  return runCatching { 10 / a }.getOrDefault(d) }", 0, "8")]
  [TestCase("fun f(a: Int): Int = runCatching { if (a < 0) error(\"neg\") else a }.getOrElse { (it.message ?: \"\").length }", -1, "3")]
  [TestCase("fun f(a: Int): Int = runCatching { if (a < 0) error(\"no\") else a }.getOrElse { e -> -(e.message ?: \"\").length }", -1, "-2")]
  [TestCase("fun f(a: Int): Boolean = runCatching { 10 / a }.isSuccess", 0, "false")]
  [TestCase("fun f(a: Int): Boolean = runCatching { 10 / a }.isFailure", 0, "true")]
  [TestCase("fun f(a: Int): Int { var n = 1\n  runCatching { n = 10 / a }\n  return n }", 0, "1")]
  [TestCase("fun f(a: Int): Int { var n = 1\n  runCatching { n = 10 / a }\n  return n }", 5, "2")]
  [TestCase("fun f(a: Int): Int = listOf(1, 0, 5).sumOf { x -> runCatching { a / x }.getOrDefault(x) }", 10, "12")]
  [TestCase("fun f(a: Int): Int = listOf(2, 0).sumOf { runCatching { 10 / it }.getOrDefault(it) }", 0, "5")]
  // getOrDefault of any value (#3393): an argument, so evaluated after the block, also when it succeeds, and only once.
  [TestCase("fun f(a: Int): Int = runCatching { listOf(10 / a) }.getOrDefault(emptyList()).size", 0, "0")]
  [TestCase("fun f(a: Int): Int = runCatching { listOf(10 / a) }.getOrDefault(emptyList()).size", 1, "1")]
  [TestCase("fun f(a: Int): Int = runCatching { mapOf(\"k\" to 10 / a) }.getOrDefault(emptyMap()).size", 0, "0")]
  [TestCase("fun f(a: Int): Int = runCatching { setOf(10 / a) }.getOrDefault(emptySet()).size", 1, "1")]
  [TestCase("class Tags(val a: String?, val b: String?)\nfun f(a: Int): String = runCatching { Tags(\"x\", \"${10 / a}\") }.getOrDefault(Tags(null, null)).b ?: \"none\"", 0, "none")]
  [TestCase("class Tags(val a: String?, val b: String?)\nfun f(a: Int): String = runCatching { Tags(\"x\", \"${10 / a}\") }.getOrDefault(Tags(null, null)).b ?: \"none\"", 1, "10")]
  [TestCase("class L { var s = \"\" }\nfun fb(l: L): List<Int> { l.s += \"f\"\n  return listOf(9) }\nfun f(a: Int): String { val l = L()\n  val r = runCatching { l.s += \"b\"\n  listOf(10 / a) }.getOrDefault(fb(l))\n  return l.s + r }", 0, "bf[9]")]
  [TestCase("class L { var s = \"\" }\nfun fb(l: L): List<Int> { l.s += \"f\"\n  return listOf(9) }\nfun f(a: Int): String { val l = L()\n  val r = runCatching { l.s += \"b\"\n  listOf(10 / a) }.getOrDefault(fb(l))\n  return l.s + r }", 1, "bf[10]")]
  [TestCase("fun f(a: Int): Int = try { runCatching { 1 }.getOrDefault(10 / a) } catch (e: ArithmeticException) { -9 }", 0, "-9")]
  [TestCase("fun f(a: Int): Int = try { runCatching { 1 }.getOrDefault(10 / a) } catch (e: ArithmeticException) { -9 }", 1, "1")]
  [TestCase("fun f(a: Int): Int = try { runCatching { 1 / a }.getOrDefault(10 / a) } catch (e: ArithmeticException) { -9 }", 0, "-9")]
  [TestCase("fun f(a: Int): Int { var n = 0\n  val r = runCatching { 10 / a }.getOrDefault(++n + 100)\n  return r * 10 + n }", 0, "1011")]
  [TestCase("fun f(a: Int): Int { var n = 0\n  val r = runCatching { 10 / a }.getOrDefault(++n + 100)\n  return r * 10 + n }", 1, "101")]
  [TestCase("fun f(a: Int): Int = listOf(2, 0).sumOf { runCatching { 10 / it }.getOrDefault(a + it) }", 1, "6")]
  [TestCase("fun f(a: Int): Int = runCatching { runCatching { 10 / a }.getOrDefault(a - 1) * 2 }.getOrDefault(a + 50)", 0, "-2")]
  [TestCase("fun f(a: Int): Int = runCatching { runCatching { 10 / a }.getOrDefault(a - 1) * 2 }.getOrDefault(a + 50)", 1, "20")]
  [TestCase("fun f(a: Int): Int = runCatching { listOf(10 / a) }.getOrDefault(listOf(a, a)).size", 0, "2")]
  [TestCase("fun f(a: Int): Int { var n = 0\n  runCatching { n += 10 / a\n  n }.getOrDefault(++n)\n  return n }", 1, "11")]
  // A property with a getter, one read through a call and a lazy one have an effect too; a stored one has none.
  [TestCase("class L { var s = \"\" }\nclass B(val v: Int, val l: L) { val g: Int get() { l.s += \"g\"\n  return v } }\nfun f(a: Int): String { val l = L()\n  val b = B(5, l)\n  val r = runCatching { l.s += \"b\"\n  10 / a }.getOrDefault(b.g)\n  return l.s + r }", 0, "bg5")]
  [TestCase("class L { var s = \"\" }\nclass B(val v: Int, val l: L) { val g: Int get() { l.s += \"g\"\n  return v } }\nfun f(a: Int): String { val l = L()\n  val b = B(5, l)\n  val r = runCatching { l.s += \"b\"\n  10 / a }.getOrDefault(b.g)\n  return l.s + r }", 1, "bg10")]
  [TestCase("class L { var s = \"\" }\nclass B(val v: Int)\nfun mk(l: L): B { l.s += \"m\"\n  return B(3) }\nfun f(a: Int): String { val l = L()\n  val r = runCatching { l.s += \"b\"\n  10 / a }.getOrDefault(mk(l).v)\n  return l.s + r }", 0, "bm3")]
  [TestCase("class L { var s = \"\" }\nclass B(val v: Int)\nfun mk(l: L): B { l.s += \"m\"\n  return B(3) }\nfun f(a: Int): String { val l = L()\n  val r = runCatching { l.s += \"b\"\n  10 / a }.getOrDefault(mk(l).v)\n  return l.s + r }", 1, "bm10")]
  [TestCase("var log = \"\"\nval top: Int get() { log += \"t\"\n  return 7 }\nfun f(a: Int): String { log = \"\"\n  val r = runCatching { log += \"b\"\n  10 / a }.getOrDefault(top)\n  return log + r }", 0, "bt7")]
  [TestCase("var log = \"\"\nval top: Int get() { log += \"t\"\n  return 7 }\nfun f(a: Int): String { log = \"\"\n  val r = runCatching { log += \"b\"\n  10 / a }.getOrDefault(top)\n  return log + r }", 1, "bt10")]
  [TestCase("class B { val bad: Int get() = throw IllegalStateException(\"bad\") }\nfun f(a: Int): String = try { \"\" + runCatching { 10 / a }.getOrDefault(B().bad) } catch (e: IllegalStateException) { \"\" + e.message }", 1, "bad")]
  [TestCase("class B(val v: Int)\nenum class M { X, Y }\nfun f(a: Int): String { val b = B(4)\n  return \"\" + runCatching { 10 / a }.getOrDefault(b.v) + runCatching { if (a == 0) error(\"x\") else M.X }.getOrDefault(M.Y).name + runCatching { 10 / a }.getOrDefault(Int.MAX_VALUE) }", 0, "4Y2147483647")]
  [TestCase("class B(val v: Int)\nenum class M { X, Y }\nfun f(a: Int): String { val b = B(4)\n  return \"\" + runCatching { 10 / a }.getOrDefault(b.v) + runCatching { if (a == 0) error(\"x\") else M.X }.getOrDefault(M.Y).name + runCatching { 10 / a }.getOrDefault(Int.MAX_VALUE) }", 1, "10X10")]
  // A loop inside a finally may leave itself; a message of a class of the module is its own property.
  [TestCase("fun f(a: Int): Int { var n = a\n  try { n += 1 } finally { for (i in 0 until 5) { if (i == 2) break\n  n += 10 } }\n  return n }", 1, "22")]
  [TestCase("class M(val message: String)\nfun f(a: Int): String = M(\"m$a\").message", 1, "m1")]
  public void Exceptions_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // getOrDefault of a value with an effect in C# (#3393): what kotlinc 2.4.21 printed for the same calls.
  [TestCase(0, "bf[9] -9 1011")]
  [TestCase(1, "bf[10] 1 101")]
  public void AnEagerDefault_RunsInCSharp(int a, string expected) {
    var module = Import("class L { var s = \"\" }\nfun fb(l: L): List<Int> { l.s += \"f\"\n  return listOf(9) }\n"
      + "fun g(a: Int): String { val l = L()\n  val r = runCatching { l.s += \"b\"\n  listOf(10 / a) }.getOrDefault(fb(l))\n  return l.s + r }\n"
      + "fun h(a: Int): Int = try { runCatching { 1 }.getOrDefault(10 / a) } catch (e: ArithmeticException) { -9 }\n"
      + "fun k(a: Int): Int { var n = 0\n  val r = runCatching { 10 / a }.getOrDefault(++n + 100)\n  return r * 10 + n }\n"
      + "fun f(a: Int): String = g(a) + \" \" + h(a) + \" \" + k(a)");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [a]), Is.EqualTo(expected), text);
  }

  // Where a value is expected, a try whose every branch throws is one of Kotlin's Nothing.
  [TestCase("fun f(a: Int): Int = try { throw IllegalStateException(\"x\") } catch (e: IllegalArgumentException) { 1 }")]
  [TestCase("fun f(a: Int): Int { val x: Int = try { throw IllegalStateException(\"x\") } catch (e: Exception) { throw e }\n  return x }")]
  [TestCase("fun g(x: Int): Int = x\nfun f(a: Int): Int = g(try { throw IllegalStateException(\"x\") } catch (e: Exception) { throw e })")]
  public void AnExceptionNoClauseKeeps_LeavesTheFunction(string source)
    => Assert.That(Run(source, 0), Does.StartWith("trap:"));

  [TestCase("fun f() { try { } catch (e: java.io.UncheckedIOException) { } }", "PLY1640")]
  [TestCase("fun f() { try { } catch (e: InterruptedException) { } }", "PLY1640")]
  [TestCase("fun f() { try { } catch (e: ArrayIndexOutOfBoundsException) { } }", "PLY1640")]
  [TestCase("fun f() { try { } catch (e: Exception?) { } }", "PLY1640")]
  [TestCase("class E\nfun f() { try { } catch (e: E) { } }", "PLY1640")]
  [TestCase("fun f(): Int { try { return 1 } finally { return 2 } }", "PLY1610")]
  [TestCase("fun f() { for (i in 0 until 2) { try { } finally { break } } }", "PLY1610")]
  [TestCase("fun f() { for (i in 0 until 2) { try { } finally { continue } } }", "PLY1610")]
  [TestCase("fun f() { outer@ for (i in 0 until 2) { try { } finally { for (j in 0 until 2) { break@outer } } } }", "PLY1610")]
  [TestCase("fun f() { try { } }", "PLY1600")]
  [TestCase("fun f() { val x = try { throw IllegalStateException() } catch (e: Exception) { throw e } }", "PLY1610")]
  [TestCase("fun g(x: Int): Int = x\nfun f(): Int { return g(try { return 1 } catch (e: Exception) { 2 }) }", "PLY1630")]
  [TestCase("fun f(): Int = runCatching { 1 }.map { it }.getOrNull() ?: 0", "PLY1630")]
  [TestCase("fun f() { runCatching { error(\"x\") }.getOrDefault(error(\"y\")) }", "PLY1610")]
  [TestCase("fun f(a: Int): Int = runCatching { a }.getOrDefault(\"x\")", "PLY1601")]
  [TestCase("fun f(a: Int): Int = runCatching { a }.getOrDefault(defaultValue = a + 1)", "PLY1630")]
  [TestCase("fun f(): Int { val s = \"x\"\n  return s.message.length }", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain(code), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  [Test]
  public void ACatchOfABaseClass_PassesOnTheClassesItLeavesAlone() {
    var module = Import("fun f(a: Int): Int = try { a } catch (e: IllegalArgumentException) { -1 }");
    var attempt = module.Functions.Single(function => function.Name == "f").Body.Statements.OfType<IrTry>().Single();
    Assert.That(attempt.Catches.Select(clause => (clause.Class.Name, clause.Body.Statements is [IrRethrow])),
      Is.EqualTo(new[] { ("ArgumentOutOfRangeException", true), ("ArgumentException", false), ("FormatException", false) }));
  }

}
