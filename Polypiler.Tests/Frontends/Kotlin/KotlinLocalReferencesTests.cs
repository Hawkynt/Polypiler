using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Callable references to local functions, to members of the enclosing object or class and to <c>File</c> (#3759): what a snippet computes in the interpreter and in C#, with what <c>kotlinc</c> 2.4.21 on JDK 27
/// printed for the same function with a <c>main</c> that prints it, and what is refused by name.
/// </summary>
[TestFixture]
public sealed class KotlinLocalReferencesTests {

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

  [TestCase("local function", "fun apply3(g: (Int) -> Int): Int = g(3)\n\nfun f(): String {\n  fun twice(x: Int) = x * 2\n  return \"${apply3(::twice)} ${listOf(1, 2).map(::twice)}\"\n}\n", "6 [2, 4]")]
  [TestCase("captured at call time", "fun texture(name: String, header: (String) -> String?): String = name + \"=\" + header(\"SIZE\")\n\nfun f(): String {\n  val headers = mutableListOf(\"TEXTURE\" to \"t\")\n  fun all(key: String) = headers.filter { it.first == key }.map { it.second }\n  fun one(key: String) = all(key).lastOrNull()\n  val early = texture(one(\"TEXTURE\")!!, ::one)\n  headers += \"SIZE\" to \"4\"\n  headers += \"SIZE\" to \"8\"\n  return early + \" \" + texture(one(\"TEXTURE\")!!, ::one)\n}\n", "t=null t=8")]
  [TestCase("reference taken before the state changes", "fun f(): String {\n  var count = 1\n  fun add(x: Int) = x + count\n  val g = ::add\n  count = 10\n  return \"${g(1)} ${listOf(1, 2).map { g(it) }}\"\n}\n", "11 [11, 12]")]
  [TestCase("member of the enclosing object", "object Shaders {\n  private fun isShader(name: String) = name.endsWith(\".glsl\")\n  fun load(files: Map<String, String>): List<String> = files.filterKeys(::isShader).keys.toList()\n}\n\nfun f(): String = \"${Shaders.load(mapOf(\"a.glsl\" to \"x\", \"b.txt\" to \"y\", \"c.glsl\" to \"z\"))}\"\n", "[a.glsl, c.glsl]")]
  [TestCase("member of the enclosing class", "class Scaler(private val by: Int) {\n  private fun scale(x: Int) = x * by\n  fun all(xs: List<Int>) = xs.map(::scale)\n}\n\nfun f(): String = \"${Scaler(3).all(listOf(1, 2))}\"\n", "[3, 6]")]
  [TestCase("local function of a method", "class C(val k: Int) {\n  fun m(): String {\n    var n = 0\n    fun add(d: Int): Int {\n      n += d * k\n      return n\n    }\n    val g = ::add\n    g(1)\n    return \"${listOf(1, 2).map(::add)} $n\"\n  }\n}\n\nfun f(): String = C(2).m()\n", "[4, 8] 8")]
  [TestCase("local function of a method with a default", "class C(val k: Int) {\n  fun m(): String {\n    fun add(d: Int, e: Int = 5): Int = d + e * k\n    val g: (Int, Int) -> Int = ::add\n    return \"${g(1, 2)} ${add(1)}\"\n  }\n}\n\nfun f(): String = C(2).m()\n", "5 11")]
  [TestCase("local function that hides a method of another signature", "class C(val k: Int) {\n  fun add(d: String): String = d\n  fun m(): String {\n    fun add(d: Int): Int = d + k\n    val g = ::add\n    return \"${g(1)} ${listOf(1, 2).map(::add)}\"\n  }\n}\n\nfun f(): String = C(2).m()\n", "3 [3, 4]")]
  [TestCase("nullable result expected", "fun pick(key: String, read: (String) -> String?): String = read(key) ?: \"none\"\n\nfun f(): String {\n  fun upper(key: String) = key.uppercase()\n  return pick(\"a\", ::upper) + \" \" + pick(\"b\") { null }\n}\n", "A none")]
  [TestCase("constructor of File", "import java.io.File\n\nfun f(): String {\n  val picked = \"/tmp\"\n  val none = \"\"\n  return \"${picked.takeIf { it.isNotEmpty() }?.let(::File)?.path} ${none.takeIf { it.isNotEmpty() }?.let(::File)?.path}\"\n}\n", "/tmp null")]
  public void ASnippet_IsKotlins(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  [TestCase("local function", "fun apply3(g: (Int) -> Int): Int = g(3)\n\nfun f(): String {\n  fun twice(x: Int) = x * 2\n  return \"${apply3(::twice)} ${listOf(1, 2).map(::twice)}\"\n}\n", "6 [2, 4]")]
  [TestCase("captured at call time", "fun texture(name: String, header: (String) -> String?): String = name + \"=\" + header(\"SIZE\")\n\nfun f(): String {\n  val headers = mutableListOf(\"TEXTURE\" to \"t\")\n  fun all(key: String) = headers.filter { it.first == key }.map { it.second }\n  fun one(key: String) = all(key).lastOrNull()\n  val early = texture(one(\"TEXTURE\")!!, ::one)\n  headers += \"SIZE\" to \"4\"\n  headers += \"SIZE\" to \"8\"\n  return early + \" \" + texture(one(\"TEXTURE\")!!, ::one)\n}\n", "t=null t=8")]
  [TestCase("reference taken before the state changes", "fun f(): String {\n  var count = 1\n  fun add(x: Int) = x + count\n  val g = ::add\n  count = 10\n  return \"${g(1)} ${listOf(1, 2).map { g(it) }}\"\n}\n", "11 [11, 12]")]
  [TestCase("member of the enclosing object", "object Shaders {\n  private fun isShader(name: String) = name.endsWith(\".glsl\")\n  fun load(files: Map<String, String>): List<String> = files.filterKeys(::isShader).keys.toList()\n}\n\nfun f(): String = \"${Shaders.load(mapOf(\"a.glsl\" to \"x\", \"b.txt\" to \"y\", \"c.glsl\" to \"z\"))}\"\n", "[a.glsl, c.glsl]")]
  [TestCase("member of the enclosing class", "class Scaler(private val by: Int) {\n  private fun scale(x: Int) = x * by\n  fun all(xs: List<Int>) = xs.map(::scale)\n}\n\nfun f(): String = \"${Scaler(3).all(listOf(1, 2))}\"\n", "[3, 6]")]
  [TestCase("local function of a method", "class C(val k: Int) {\n  fun m(): String {\n    var n = 0\n    fun add(d: Int): Int {\n      n += d * k\n      return n\n    }\n    val g = ::add\n    g(1)\n    return \"${listOf(1, 2).map(::add)} $n\"\n  }\n}\n\nfun f(): String = C(2).m()\n", "[4, 8] 8")]
  [TestCase("local function of a method with a default", "class C(val k: Int) {\n  fun m(): String {\n    fun add(d: Int, e: Int = 5): Int = d + e * k\n    val g: (Int, Int) -> Int = ::add\n    return \"${g(1, 2)} ${add(1)}\"\n  }\n}\n\nfun f(): String = C(2).m()\n", "5 11")]
  [TestCase("local function that hides a method of another signature", "class C(val k: Int) {\n  fun add(d: String): String = d\n  fun m(): String {\n    fun add(d: Int): Int = d + k\n    val g = ::add\n    return \"${g(1)} ${listOf(1, 2).map(::add)}\"\n  }\n}\n\nfun f(): String = C(2).m()\n", "3 [3, 4]")]
  [TestCase("nullable result expected", "fun pick(key: String, read: (String) -> String?): String = read(key) ?: \"none\"\n\nfun f(): String {\n  fun upper(key: String) = key.uppercase()\n  return pick(\"a\", ::upper) + \" \" + pick(\"b\") { null }\n}\n", "A none")]
  [TestCase("constructor of File", "import java.io.File\n\nfun f(): String {\n  val picked = \"/tmp\"\n  val none = \"\"\n  return \"${picked.takeIf { it.isNotEmpty() }?.let(::File)?.path} ${none.takeIf { it.isNotEmpty() }?.let(::File)?.path}\"\n}\n", "/tmp null")]
  public void ASnippet_RunsInCSharp(string name, string source, string expected)
    => Assert.That(RunCSharp(source), Is.EqualTo(expected), name);

  [TestCase("fun call(g: (Int) -> Int) = g(1)\n\nfun f(): String {\n  val n = 2\n  return \"\" + call(::n)\n}\n", "'::n' names nothing the file declares")]
  [TestCase("fun call(g: (Int) -> Int) = g(1)\n\nfun f(): String {\n  fun twice(x: Int, y: Int) = x * y\n  return \"\" + call(::twice)\n}\n", "no 'twice' takes the 1 parameters")]
  public void OutsideTheSubset_IsRefused(string source, string message)
    => Assert.That(Refusal(source), Does.Contain(message));

}
