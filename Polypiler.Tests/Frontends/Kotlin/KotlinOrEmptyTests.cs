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
/// <c>orEmpty()</c> of a nullable array, list, set or map (#3569), as MediaDroyd's ShaderFolder lists its folder.
/// </summary>
[TestFixture]
public sealed class KotlinOrEmptyTests {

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
  [TestCase("array", "fun f(): String {\n  val a: Array<String>? = null\n  val b: Array<String>? = arrayOf(\"x\", \"y\")\n  return \"${a.orEmpty().size} ${b.orEmpty().joinToString()}\"\n}\n", "0 x, y")]
  [TestCase("list", "fun f(): String {\n  val l: List<Int>? = null\n  val m: List<Int>? = listOf(1)\n  return \"${l.orEmpty().size} ${m.orEmpty()}\"\n}\n", "0 [1]")]
  [TestCase("map", "fun f(): String {\n  val m: Map<String, Int>? = null\n  val n: Map<String, Int>? = mapOf(\"k\" to 1)\n  return \"${m.orEmpty().size} ${n.orEmpty()}\"\n}\n", "0 {k=1}")]
  [TestCase("hash map", "fun f(): String {\n  val h: HashMap<String, Int>? = null\n  val g: HashMap<String, Int>? = hashMapOf(\"b\" to 2, \"a\" to 1)\n  return \"${h.orEmpty().size} ${g.orEmpty()}\"\n}\n", "0 {a=1, b=2}")]
  [TestCase("the same array", "fun f(): String {\n  val b: Array<Int>? = arrayOf(1, 2)\n  val c = b.orEmpty()\n  b!![0] = 9\n  return \"\" + c[0]\n}\n", "9")]
  public void ASnippet_IsKotlins(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  [TestCase("array", "fun f(): String {\n  val a: Array<String>? = null\n  val b: Array<String>? = arrayOf(\"x\", \"y\")\n  return \"${a.orEmpty().size} ${b.orEmpty().joinToString()}\"\n}\n", "0 x, y")]
  [TestCase("list", "fun f(): String {\n  val l: List<Int>? = null\n  val m: List<Int>? = listOf(1)\n  return \"${l.orEmpty().size} ${m.orEmpty()}\"\n}\n", "0 [1]")]
  [TestCase("map", "fun f(): String {\n  val m: Map<String, Int>? = null\n  val n: Map<String, Int>? = mapOf(\"k\" to 1)\n  return \"${m.orEmpty().size} ${n.orEmpty()}\"\n}\n", "0 {k=1}")]
  [TestCase("hash map", "fun f(): String {\n  val h: HashMap<String, Int>? = null\n  val g: HashMap<String, Int>? = hashMapOf(\"b\" to 2, \"a\" to 1)\n  return \"${h.orEmpty().size} ${g.orEmpty()}\"\n}\n", "0 {a=1, b=2}")]
  [TestCase("the same array", "fun f(): String {\n  val b: Array<Int>? = arrayOf(1, 2)\n  val c = b.orEmpty()\n  b!![0] = 9\n  return \"\" + c[0]\n}\n", "9")]
  public void ASnippet_RunsInCSharp(string name, string source, string expected)
    => Assert.That(RunCSharp(source), Is.EqualTo(expected), name);

}
