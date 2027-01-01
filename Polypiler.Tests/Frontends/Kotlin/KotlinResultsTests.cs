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
/// <c>Result&lt;T&gt;</c> as a value (#3513): what a snippet computes in the interpreter and in C#, with what
/// <c>kotlinc</c> 2.4.21 on JDK 27 printed for the same code, and what is refused by name.
/// </summary>
[TestFixture]
public sealed class KotlinResultsTests {

  /// <summary>The functions the cases share, after the example of #3513 and MediaDroyd's MpvShader.</summary>
  private const string Shared = "fun half(n: Int): Result<Int> = if (n % 2 == 0) Result.success(n / 2) else Result.failure(IllegalArgumentException(\"odd $n\"))\n\nclass Texture(val name: String, val w: Int)\n\nfun texture(n: Int): Result<Texture> {\n    fun refuse(why: String) = Result.failure<Texture>(IllegalArgumentException(why))\n    if (n < 0) return refuse(\"negative $n\")\n    if (n == 0) return refuse(\"empty\")\n    return Result.success(Texture(\"t$n\", n * 2))\n}\n\nfun g(r: Result<Int>): Int = r.getOrElse { it.message!!.length }\n\nclass Box(val r: Result<Int>)\n\nfun nul(b: Boolean): Result<Int?> = if (b) Result.success(null) else Result.failure(IllegalStateException(\"no\"))\n\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Program(string body) => Shared + "fun f(): String {\n    " + body + "\n}\n";

  // Each case's expected text is what kotlinc 2.4.21 printed for the same function, built with a `main` that prints it.
  [TestCase("getOrNull", "return \"${half(4).getOrNull()} ${half(3).getOrNull()}\"", "2 null")]
  [TestCase("exceptionOrNull", "return \"${half(3).exceptionOrNull()?.message} ${half(4).exceptionOrNull()?.message}\"", "odd 3 null")]
  [TestCase("fold as a value", "return half(4).fold({ \"ok $it\" }, { \"no ${it.message}\" }) + \" \" + half(5).fold({ \"ok $it\" }, { \"no ${it.message}\" })", "ok 2 no odd 5")]
  [TestCase("isSuccess and getOrElse", "return \"${half(4).isSuccess} ${half(3).isFailure} ${half(4).isFailure} ${half(3).isSuccess} ${half(3).getOrElse { -1 }} ${half(8).getOrElse { -1 }}\"", "true true false false -1 4")]
  [TestCase("getOrThrow", "return try { \"\" + half(3).getOrThrow() } catch (e: IllegalArgumentException) { \"iae \" + e.message } + \" \" + half(10).getOrThrow()", "iae odd 3 5")]
  [TestCase("getOrDefault", "return \"${half(3).getOrDefault(7)} ${half(2).getOrDefault(7)}\"", "7 1")]
  [TestCase("nullable value", "return \"${nul(true).getOrNull()} ${nul(true).isSuccess} ${nul(true).getOrThrow()} ${nul(false).getOrNull()} ${nul(false).exceptionOrNull()?.message}\"", "null true null null no")]
  [TestCase("local and parameter", "val r: Result<String> = Result.success(\"a\")\n    return \"${r.getOrNull()} ${g(half(6))} ${g(half(7))}\"", "a 3 5")]
  [TestCase("fold as statements", "var acc = \"\"\n    half(4).fold({ acc += \"s$it\" }, { acc += \"f\" + it.message })\n    half(1).fold({ acc += \"s$it\" }, { acc += \" f\" + it.message })\n    return acc", "s2 fodd 1")]
  [TestCase("MediaDroyd texture", "val textures = mutableListOf<Texture>()\n    var unsupported: String? = null\n    for (n in listOf(2, 0, -1, 3)) texture(n).fold({ textures += it }, { unsupported = unsupported ?: \"the texture $n: ${it.message}\" })\n    return \"${textures.map { it.name + \"/\" + it.w }} $unsupported\"", "[t2/4, t3/6] the texture 0: empty")]
  [TestCase("getOrElse named", "return \"\" + half(3).getOrElse { e -> if (e.message == \"odd 3\") 100 else 200 }", "100")]
  [TestCase("property", "val box = Box(half(12))\n    return \"${box.r.isSuccess} ${box.r.getOrNull()}\"", "true 6")]
  [TestCase("getOrThrow of a nullable", "return try { \"\" + nul(false).getOrThrow() } catch (e: IllegalStateException) { \"ise \" + e.message }", "ise no")]
  [TestCase("nullable result", "val r: Result<Int>? = Result.success(1)\n    return \"\" + r?.getOrNull() + \" \" + r!!.isSuccess", "1 true")]
  [TestCase("fold of the expected type", "val s: String? = half(3).fold({ \"a\" }, { null })\n    val t: String? = half(2).fold({ \"a\" }, { null })\n    return \"$s $t\"", "null a")]
  public void AResult_IsKotlins(string name, string body, string expected)
    => Assert.That(IrInterpreter.InstantiateHosted(Import(Program(body)), new FixedHost([], new Dictionary<string, string>())).Call("f", []), Is.EqualTo(expected), name);

  [TestCase("getOrNull", "return \"${half(4).getOrNull()} ${half(3).getOrNull()}\"", "2 null")]
  [TestCase("exceptionOrNull", "return \"${half(3).exceptionOrNull()?.message} ${half(4).exceptionOrNull()?.message}\"", "odd 3 null")]
  [TestCase("fold as a value", "return half(4).fold({ \"ok $it\" }, { \"no ${it.message}\" }) + \" \" + half(5).fold({ \"ok $it\" }, { \"no ${it.message}\" })", "ok 2 no odd 5")]
  [TestCase("isSuccess and getOrElse", "return \"${half(4).isSuccess} ${half(3).isFailure} ${half(4).isFailure} ${half(3).isSuccess} ${half(3).getOrElse { -1 }} ${half(8).getOrElse { -1 }}\"", "true true false false -1 4")]
  [TestCase("getOrThrow", "return try { \"\" + half(3).getOrThrow() } catch (e: IllegalArgumentException) { \"iae \" + e.message } + \" \" + half(10).getOrThrow()", "iae odd 3 5")]
  [TestCase("getOrDefault", "return \"${half(3).getOrDefault(7)} ${half(2).getOrDefault(7)}\"", "7 1")]
  [TestCase("nullable value", "return \"${nul(true).getOrNull()} ${nul(true).isSuccess} ${nul(true).getOrThrow()} ${nul(false).getOrNull()} ${nul(false).exceptionOrNull()?.message}\"", "null true null null no")]
  [TestCase("local and parameter", "val r: Result<String> = Result.success(\"a\")\n    return \"${r.getOrNull()} ${g(half(6))} ${g(half(7))}\"", "a 3 5")]
  [TestCase("fold as statements", "var acc = \"\"\n    half(4).fold({ acc += \"s$it\" }, { acc += \"f\" + it.message })\n    half(1).fold({ acc += \"s$it\" }, { acc += \" f\" + it.message })\n    return acc", "s2 fodd 1")]
  [TestCase("MediaDroyd texture", "val textures = mutableListOf<Texture>()\n    var unsupported: String? = null\n    for (n in listOf(2, 0, -1, 3)) texture(n).fold({ textures += it }, { unsupported = unsupported ?: \"the texture $n: ${it.message}\" })\n    return \"${textures.map { it.name + \"/\" + it.w }} $unsupported\"", "[t2/4, t3/6] the texture 0: empty")]
  [TestCase("getOrElse named", "return \"\" + half(3).getOrElse { e -> if (e.message == \"odd 3\") 100 else 200 }", "100")]
  [TestCase("property", "val box = Box(half(12))\n    return \"${box.r.isSuccess} ${box.r.getOrNull()}\"", "true 6")]
  [TestCase("getOrThrow of a nullable", "return try { \"\" + nul(false).getOrThrow() } catch (e: IllegalStateException) { \"ise \" + e.message }", "ise no")]
  [TestCase("nullable result", "val r: Result<Int>? = Result.success(1)\n    return \"\" + r?.getOrNull() + \" \" + r!!.isSuccess", "1 true")]
  [TestCase("fold of the expected type", "val s: String? = half(3).fold({ \"a\" }, { null })\n    val t: String? = half(2).fold({ \"a\" }, { null })\n    return \"$s $t\"", "null a")]
  public void AResult_RunsInCSharp(string name, string body, string expected) {
    var code = LegalizedCSharp.Emit(Import(Program(body)), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(code, false).Method("f").Invoke(null, []), Is.EqualTo(expected), code);
  }

  [TestCase("return half(4).map { it * 10 }.getOrNull().toString()", "the member 'map' of a Result")]
  [TestCase("half(4).onSuccess { }\n    return \"\"", "the member 'onSuccess' of a Result")]
  [TestCase("half(4).onFailure { }\n    return \"\"", "the member 'onFailure' of a Result")]
  [TestCase("return \"\" + half(4).recover { 0 }.getOrNull()", "the member 'recover' of a Result")]
  [TestCase("return \"\" + half(4).mapCatching { it }.getOrNull()", "the member 'mapCatching' of a Result")]
  [TestCase("return half(4).toString()", "the member 'toString' of a Result")]
  [TestCase("return \"${half(4)}\"", "the text of a Result")]
  [TestCase("return \"\" + (half(4) == half(4))", "== of two Results")]
  [TestCase("val l: List<Result<Int>> = listOf()\n    return \"\" + l.size", "a Result as a type argument of List")]
  [TestCase("return \"\" + half(4).getOrDefault(1, 2)", "the member 'getOrDefault' of a Result")]
  [TestCase("return \"\" + Result.failure(IllegalStateException(\"x\")).isFailure", "Result.failure where the type of its value is not known")]
  [TestCase("return \"\" + Result.success(1, 2).isSuccess", "Result.success of other than one argument")]
  [TestCase("return \"\" + Result.success<Int, Int>(1).isSuccess", "Result.success takes one type argument")]
  [TestCase("return \"\" + Result.failure<Int>(\"x\").isFailure", "Result.failure of a")]
  [TestCase("return \"\" + Result.runCatching { 1 }.isSuccess", "Result.runCatching is outside the imported subset")]
  [TestCase("val r: Result<Unit> = Result.success(Unit)\n    return \"\" + r.isSuccess", "a Result of")]
  [TestCase("val r: Result<Char> = Result.success('a')\n    return \"\" + r.isSuccess", "a Result of Char")]
  [TestCase("return \"\" + Result.success('a').isSuccess", "a Result of Char")]
  [TestCase("return \"\" + half(4).value", "the member 'value' of a Result")]
  [TestCase("return \"\" + half(4).fold(onSuccess = { 1 }, onFailure = { 2 })", "a named or spread argument of fold")]
  [TestCase("return \"\" + half(4).fold({ 1 }, { \"x\" })", "fold whose lambdas give")]
  [TestCase("val r: Result<Int>? = null\n    return \"\" + r?.fold({ 1 }, { 2 })", "?.fold of a nullable Result")]
  public void OutsideTheSubset_IsRefusedByName(string body, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", Program(body));
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(string.Join(Environment.NewLine, result.Diagnostics), Does.Contain(message));
    });
  }

  [TestCase("class Result(val n: Int) {\n  fun getOrNull(): Int = n\n}\n\nfun f(): String = \"\" + Result(3).getOrNull()\n", "3")]
  [TestCase("class Result(val n: Int)\n\nfun g(): List<Result> = listOf(Result(3))\n\nfun f(): String = \"\" + g()[0].n\n", "3")]
  [TestCase("object Result {\n  fun success(n: Int): Int = n + 1\n}\n\nfun f(): String = \"\" + Result.success(2)\n", "3")]
  public void AClassOfTheProgramNamedResult_IsTheProgramsOwn(string source, string expected)
    => Assert.That(IrInterpreter.InstantiateHosted(Import(source), new FixedHost([], new Dictionary<string, string>())).Call("f", []), Is.EqualTo(expected));

  [Test]
  public void AResultOfEachType_HasOneClass() {
    var types = Import(Program("return \"\" + half(2).isSuccess + nul(true).isSuccess + half(4).isFailure")).Types.Select(type => type.Name).Where(name => name.StartsWith("Result_", StringComparison.Ordinal)).ToList();
    Assert.That(types, Is.EquivalentTo(new[] { "Result_i32", "Result_i32_", "Result_Texture" }));
  }

}
