using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// An <c>if</c> or a <c>when</c> some of whose branches jump, used as an argument or an operand (#3567), as MediaDroyd's MpvShader evaluates its sizes.
/// </summary>
[TestFixture]
public sealed class KotlinJumpingBranchesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static object? Run(string source) => IrInterpreter.InstantiateHosted(Import(source), new FixedHost([], new Dictionary<string, string>())).Call("f", []);

  private static object? RunCSharp(string source) {
    var code = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    return GeneratedCSharp.Compile(code, false).Method("f").Invoke(null, []);
  }

  private static string Refusal(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Module, Is.Null);
    return string.Join(Environment.NewLine, result.Diagnostics);
  }

  // Each case's expected text is what kotlinc 2.4.21 on JDK 27 printed for the same function with a `main` that prints it.
  [TestCase("when argument", "fun w(s: String): Int? {\n  val l = mutableListOf<Int>()\n  l.add(when (s) { \"a\" -> 1; \"b\" -> 2; else -> return null })\n  return l[0] * 10\n}\n\nfun f(): String = \"${w(\"a\")} ${w(\"b\")} ${w(\"c\")}\"\n", "10 20 null")]
  [TestCase("if operand throws", "fun t(x: Boolean): Int = 1 + (if (x) 2 else throw IllegalStateException(\"t\"))\n\nfun f(): String = \"${t(true)} \" + (try { \"\" + t(false) } catch (e: IllegalStateException) { \"ise \" + e.message })\n", "3 ise t")]
  [TestCase("break and continue", "fun f(): String {\n  val out = mutableListOf<Int>()\n  for (i in 0 until 6) out.add(if (i > 3) break else if (i == 1) continue else i * 3)\n  return out.toString()\n}\n", "[0, 6, 9]")]
  [TestCase("operand before keeps its order", "var log = \"\"\n\nfun note(s: String): Int {\n  log += s\n  return s.length\n}\n\nfun g(x: Int): Int? {\n  val v = note(\"ab\") + (if (x > 0) x else return null)\n  return v\n}\n\nfun f(): String = \"${g(3)} ${g(0)} $log\"\n", "5 null abab")]
  [TestCase("argument before keeps its order", "var log = \"\"\n\nfun note(s: String): Int {\n  log += s\n  return s.length\n}\n\nfun sum(a: Int, b: Int): Int = a + b\n\nfun g(x: Int): Int? = sum(note(\"q\"), when { x > 0 -> x; else -> return null })\n\nfun f(): String = \"${g(4)} ${g(-1)} $log\"\n", "5 null qq")]
  [TestCase("when in the last branch jumps first", "fun g(x: Int): Int? = 2 * (when { x < 0 -> return null; x == 0 -> 7; else -> x })\n\nfun f(): String = \"${g(-1)} ${g(0)} ${g(5)}\"\n", "null 14 10")]
  public void ASnippet_IsKotlins(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  [TestCase("when argument", "fun w(s: String): Int? {\n  val l = mutableListOf<Int>()\n  l.add(when (s) { \"a\" -> 1; \"b\" -> 2; else -> return null })\n  return l[0] * 10\n}\n\nfun f(): String = \"${w(\"a\")} ${w(\"b\")} ${w(\"c\")}\"\n", "10 20 null")]
  [TestCase("if operand throws", "fun t(x: Boolean): Int = 1 + (if (x) 2 else throw IllegalStateException(\"t\"))\n\nfun f(): String = \"${t(true)} \" + (try { \"\" + t(false) } catch (e: IllegalStateException) { \"ise \" + e.message })\n", "3 ise t")]
  [TestCase("break and continue", "fun f(): String {\n  val out = mutableListOf<Int>()\n  for (i in 0 until 6) out.add(if (i > 3) break else if (i == 1) continue else i * 3)\n  return out.toString()\n}\n", "[0, 6, 9]")]
  [TestCase("operand before keeps its order", "var log = \"\"\n\nfun note(s: String): Int {\n  log += s\n  return s.length\n}\n\nfun g(x: Int): Int? {\n  val v = note(\"ab\") + (if (x > 0) x else return null)\n  return v\n}\n\nfun f(): String = \"${g(3)} ${g(0)} $log\"\n", "5 null abab")]
  [TestCase("argument before keeps its order", "var log = \"\"\n\nfun note(s: String): Int {\n  log += s\n  return s.length\n}\n\nfun sum(a: Int, b: Int): Int = a + b\n\nfun g(x: Int): Int? = sum(note(\"q\"), when { x > 0 -> x; else -> return null })\n\nfun f(): String = \"${g(4)} ${g(-1)} $log\"\n", "5 null qq")]
  [TestCase("when in the last branch jumps first", "fun g(x: Int): Int? = 2 * (when { x < 0 -> return null; x == 0 -> 7; else -> x })\n\nfun f(): String = \"${g(-1)} ${g(0)} ${g(5)}\"\n", "null 14 10")]
  public void ASnippet_RunsInCSharp(string name, string source, string expected)
    => Assert.That(RunCSharp(source), Is.EqualTo(expected), name);

  [TestCase("fun g(x: Int): Int = 1 + (if (x > 0) { println(x); x } else return 0)\n\nfun f(): String = \"\" + g(1)\n", "an if whose branches hold statements")]
  [TestCase("fun g(x: Int): Int? = 1 + (when { x > 0 -> return 1; else -> return null })\n\nfun f(): String = \"\" + g(1)\n", "a when whose branches hold statements")]
  public void OutsideTheSubset_IsRefused(string source, string message)
    => Assert.That(Refusal(source), Does.Contain(message));

}
