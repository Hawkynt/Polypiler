using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>AutoCloseable</c> and <c>use</c> (#2588): the interface the module declares where a class names
/// it, and the block that closes its resource on every way out, as Kotlin's <c>use</c> does. What a
/// snippet computes in the interpreter and what stays refused; the expected values are kotlinc 2.4.21's.
/// </summary>
[TestFixture]
public sealed class KotlinCloseablesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // A resource that counts in the log when it is closed, and throws from close() where it is told to.
  private const string Resource = "var log = 0\nclass R(private val fail: Boolean) : AutoCloseable {\n  fun read(a: Int): Int {\n    log = log * 10 + 1\n    if (a < 0) throw IllegalStateException(\"read\")\n    return a * 2\n  }\n  override fun close() {\n    log = log * 10 + 2\n    if (fail) throw IllegalArgumentException(\"close\")\n  }\n}\n";

  [TestCase(Resource + "fun f(a: Int): Int {\n  log = 0\n  val v = R(false).use { r -> r.read(a) }\n  return v * 100 + log\n}", 3, "612")]
  [TestCase(Resource + "fun f(a: Int): Int {\n  log = 0\n  R(false).use { it.read(a) }\n  return log\n}", 3, "12")]
  [TestCase(Resource + "fun g(a: Int): Int {\n  R(false).use { r ->\n    if (a > 0) return r.read(a)\n  }\n  return -1\n}\nfun f(a: Int): Int {\n  log = 0\n  return g(a) * 100 + log\n}", 4, "812")]
  [TestCase(Resource + "fun g(a: Int): Int {\n  R(false).use { r ->\n    if (a > 0) return r.read(a)\n  }\n  return -1\n}\nfun f(a: Int): Int {\n  log = 0\n  return g(a) * 100 + log\n}", 0, "-98")]
  [TestCase(Resource + "fun f(a: Int): Int {\n  log = 0\n  return try {\n    R(false).use { it.read(a) }\n  } catch (e: IllegalStateException) {\n    -log\n  }\n}", -1, "-12")]
  [TestCase(Resource + "fun f(a: Int): Int {\n  log = 0\n  return try {\n    R(true).use { it.read(a) }\n  } catch (e: IllegalStateException) {\n    -log\n  } catch (e: IllegalArgumentException) {\n    -1000 - log\n  }\n}", -1, "-12")]
  [TestCase(Resource + "fun f(a: Int): Int {\n  log = 0\n  return try {\n    R(true).use { it.read(a) }\n  } catch (e: IllegalStateException) {\n    -log\n  } catch (e: IllegalArgumentException) {\n    -1000 - log\n  }\n}", 1, "-1012")]
  [TestCase(Resource + "fun f(a: Int): Int {\n  log = 0\n  var n = 0\n  for (i in 0 until a) {\n    R(false).use { r ->\n      if (i == 1) continue\n      n += r.read(i)\n    }\n  }\n  return n * 10000 + log\n}", 3, "52212")]
  // A labelled return whose value takes its type from the lambda's result (#3419): kotlinc 2.4.21 printed the same.
  [TestCase("class L : AutoCloseable {\n  val log = mutableListOf<String>()\n  override fun close() { log += \"close\" }\n}\nfun f(a: Int): String {\n  val l = L()\n  val xs: List<Int> = l.use { r -> if (a < 0) return@use emptyList()\n    l.log += \"body\"\n    listOf(a) }\n  return \"$xs ${l.log}\"\n}", -1, "[] [close]")]
  [TestCase("class L : AutoCloseable {\n  val log = mutableListOf<String>()\n  override fun close() { log += \"close\" }\n}\nfun f(a: Int): String {\n  val l = L()\n  val xs: List<Int> = l.use { r -> if (a < 0) return@use emptyList()\n    l.log += \"body\"\n    listOf(a) }\n  return \"$xs ${l.log}\"\n}", 2, "[2] [body, close]")]
  [TestCase("class L : AutoCloseable {\n  val log = mutableListOf<String>()\n  override fun close() { log += \"close\" }\n}\nfun f(a: Int): String {\n  val l = L()\n  val n = l.use { if (a == 0) return@use emptySet()\n    setOf(a, a + 1) }\n  return \"${n.size} ${l.log}\"\n}", 0, "0 [close]")]
  [TestCase("class L : AutoCloseable {\n  val log = mutableListOf<String>()\n  override fun close() { log += \"close\" }\n}\nfun f(a: Int): String {\n  val l = L()\n  val n = l.use { if (a == 0) return@use emptySet()\n    setOf(a, a + 1) }\n  return \"${n.size} ${l.log}\"\n}", 2, "2 [close]")]
  [TestCase("fun f(a: Int): String {\n  val xs: List<Int> = a.let { if (it < 0) return@let emptyList()\n    listOf(it, it) }\n  return xs.toString()\n}", -1, "[]")]
  [TestCase("fun f(a: Int): String {\n  val xs: List<Int> = a.let { if (it < 0) return@let emptyList()\n    listOf(it, it) }\n  return xs.toString()\n}", 2, "[2, 2]")]
  [TestCase("fun f(a: Int): Int = a.let { if (it < 0) return@let emptyMap()\n  mapOf(it to \"x\") }.size", -1, "0")]
  [TestCase("fun f(a: Int): Int = a.let { if (it < 0) return@let emptyMap()\n  mapOf(it to \"x\") }.size", 0, "1")]
  [TestCase("fun f(a: Int): String {\n  val v = a.let { if (it < 0) return@let null\n    it * 2 }\n  return \"$v\"\n}", -1, "null")]
  [TestCase("fun f(a: Int): String {\n  val v = a.let { if (it < 0) return@let null\n    it * 2 }\n  return \"$v\"\n}", 2, "4")]
  public void ALabelledReturn_TakesTheTypeOfTheLambda(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  public void Use_ClosesOnEveryWayOut(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // An interface extending it; a value of the interface closed; an object implementing it; a class
  // that declares AutoCloseable itself keeps its own.
  [TestCase("interface Sink : AutoCloseable {\n  fun put(v: Int)\n}\nvar total = 0\nclass Adder : Sink {\n  override fun put(v: Int) { total += v }\n  override fun close() { total *= 10 }\n}\nfun open(): Sink = Adder()\nfun f(a: Int): Int {\n  total = 0\n  open().use { it.put(a) }\n  return total\n}", 4, "40")]
  [TestCase("var closed = 0\nobject Shared : AutoCloseable {\n  override fun close() { closed++ }\n}\nfun f(a: Int): Int {\n  closed = 0\n  val c: AutoCloseable = Shared\n  c.close()\n  return Shared.use { a } + closed\n}", 1, "3")]
  [TestCase("interface AutoCloseable {\n  fun close(): Int\n}\nclass C : AutoCloseable {\n  override fun close(): Int = 7\n}\nfun f(a: Int): Int = C().close() + a", 1, "8")]
  public void AutoCloseable_IsAnInterfaceOfTheModule(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [Test]
  public void TheInterface_IsDeclaredOnlyWhereItIsNamed() {
    Assert.Multiple(() => {
      Assert.That(Import("fun f(a: Int): Int = a").Types.OfType<IrInterfaceType>(), Is.Empty);
      Assert.That(Import("class C : AutoCloseable {\n  override fun close() {}\n}").Types.OfType<IrInterfaceType>().Select(type => type.Name), Is.EqualTo(new[] { "AutoCloseable" }));
    });
  }

  [TestCase("fun f(a: Int): Int = a.use { it }", "PLY1630")]
  [TestCase("fun f(a: Int?): Int = a?.use { 1 } ?: 0", "PLY1630")]
  [TestCase("class C : AutoCloseable\nfun f(a: Int): Int = a", "PLY1640")]
  [TestCase("class C(val x: Int)\nfun f(a: Int): Int = C(a).use { 1 }", "PLY1630")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }

}
