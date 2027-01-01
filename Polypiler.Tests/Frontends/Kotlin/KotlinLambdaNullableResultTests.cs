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
/// The result of an inlined lambda that ends in a call, an index or a member read of a nullable type (#4087):
/// nullable, never unwrapped, so <c>x?.let { m.put(k, it) }</c> and <c>File(p).let { it.parent }</c> give the
/// <c>null</c> kotlinc gives. Every expected text is what kotlinc 2.4.21 on openjdk 27 printed for the same function.
/// </summary>
[TestFixture]
public sealed class KotlinLambdaNullableResultTests {

  private const string Imports = "import java.io.File\n";

  private static readonly Dictionary<string, string> _none = [];

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Imports + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private const string Statement = "fun a(p: String): String { val opt: String? = if (p.isEmpty()) null else p; val m = mutableMapOf<String, String>(); opt?.let { m.put(\"o\", it) }; return \"${m[\"o\"]} ${m.size}\" }";
  private const string Value = "fun b(p: String): String { val opt: String? = if (p.isEmpty()) null else p; val m = mutableMapOf<String, String>(); val r = opt?.let { m.put(\"o\", it) }; return \"$r ${m.size}\" }";
  private const string MemberRead = "fun c(p: String): String { val s: String? = File(p).let { it.parent }; return s ?: \"none\" }";
  private const string NullableAlready = "fun e(p: String): String { val opt: String? = if (p.isEmpty()) null else p; val r = opt?.let { if (it.length > 1) it else null }; return \"$r\" }";
  private const string Index = "fun g(p: String): String { val opt: String? = if (p.isEmpty()) null else p; val m = mutableMapOf(\"x\" to \"1\"); val r = opt?.let { m[it] }; return \"$r\" }";
  private const string PlainLet = "fun h(p: String): String { val m = mutableMapOf<String, String>(); p.let { m.put(\"k\", it) }; return \"${m[\"k\"]}\" }";
  private const string Map = "fun i(p: String): String { val m = mutableMapOf<String, String>(); val r = listOf(p).map { m.put(it, \"v\") }; return \"$r\" }";
  private const string Elvis = "fun j(p: String): String { val opt: String? = if (p.isEmpty()) null else p; val m = mutableMapOf<String, String>(); val r = opt?.let { m.put(\"o\", it) } ?: \"none\"; return r }";
  private const string PlainLetValue = "fun k(p: String): String { val m = mutableMapOf<String, String>(); val r = p.let { m.put(\"k\", it) }; return \"$r\" }";
  private const string Twice = "fun l(p: String): String { val opt: String? = if (p.isEmpty()) null else p; val m = mutableMapOf<String, String>(); opt?.let { m.put(\"o\", it) }; opt?.let { m.put(\"o\", it + \"2\") }; return \"${m[\"o\"]} ${m.size}\" }";
  private const string Also = "fun also1(p: String): String { val opt: String? = if (p.isEmpty()) null else p; val m = mutableMapOf<String, String>(); opt?.also { m.put(\"o\", it) }; return \"${m[\"o\"]} ${m.size}\" }";
  private const string SmartCast = "fun smart(p: String): String { val x: String? = if (p.isEmpty()) null else p; return if (x != null) x.let { x } else \"n\" }";
  private const string NotNullCall = "fun value(p: String): String { val m = mutableMapOf(\"ab\" to 1, \"\" to 2, \"x\" to 3); val r: Int = p.let { m.getValue(it) }; return (r + 1).toString() }";
  private const string PreparedCache = "class Choice(val key: String)\nfun made(p: String): String {\n  val message: String? = if (p.length > 1) p else null\n  val enlarger: Choice? = if (p.isEmpty()) null else Choice(p + \"!\")\n  val m = mutableMapOf<String, String>()\n  m.put(\"title\", \"t\")\n  message?.let { m.put(\"message\", it) }\n  enlarger?.let { m.put(\"enlarger\", it.key) }\n  return \"${m[\"title\"]} ${m[\"message\"]} ${m[\"enlarger\"]} ${m.size}\"\n}";

  [TestCase(Statement, "a", "ab", "ab 1", TestName = "{m}(Statement, ab)")]
  [TestCase(Statement, "a", "", "null 0", TestName = "{m}(Statement, empty)")]
  [TestCase(Statement, "a", "x", "x 1", TestName = "{m}(Statement, x)")]
  [TestCase(Value, "b", "ab", "null 1", TestName = "{m}(Value, ab)")]
  [TestCase(Value, "b", "", "null 0", TestName = "{m}(Value, empty)")]
  [TestCase(Value, "b", "x", "null 1", TestName = "{m}(Value, x)")]
  [TestCase(MemberRead, "c", "ab", "none", TestName = "{m}(MemberRead, ab)")]
  [TestCase(MemberRead, "c", "", "none", TestName = "{m}(MemberRead, empty)")]
  [TestCase(MemberRead, "c", "x", "none", TestName = "{m}(MemberRead, x)")]
  [TestCase(NullableAlready, "e", "ab", "ab", TestName = "{m}(NullableAlready, ab)")]
  [TestCase(NullableAlready, "e", "", "null", TestName = "{m}(NullableAlready, empty)")]
  [TestCase(NullableAlready, "e", "x", "null", TestName = "{m}(NullableAlready, x)")]
  [TestCase(Index, "g", "ab", "null", TestName = "{m}(Index, ab)")]
  [TestCase(Index, "g", "", "null", TestName = "{m}(Index, empty)")]
  [TestCase(Index, "g", "x", "1", TestName = "{m}(Index, x)")]
  [TestCase(PlainLet, "h", "ab", "ab", TestName = "{m}(PlainLet, ab)")]
  [TestCase(PlainLet, "h", "", "", TestName = "{m}(PlainLet, empty)")]
  [TestCase(PlainLet, "h", "x", "x", TestName = "{m}(PlainLet, x)")]
  [TestCase(Elvis, "j", "ab", "none", TestName = "{m}(Elvis, ab)")]
  [TestCase(Elvis, "j", "", "none", TestName = "{m}(Elvis, empty)")]
  [TestCase(Elvis, "j", "x", "none", TestName = "{m}(Elvis, x)")]
  [TestCase(PlainLetValue, "k", "ab", "null", TestName = "{m}(PlainLetValue, ab)")]
  [TestCase(PlainLetValue, "k", "", "null", TestName = "{m}(PlainLetValue, empty)")]
  [TestCase(PlainLetValue, "k", "x", "null", TestName = "{m}(PlainLetValue, x)")]
  [TestCase(Twice, "l", "ab", "ab2 1", TestName = "{m}(Twice, ab)")]
  [TestCase(Twice, "l", "", "null 0", TestName = "{m}(Twice, empty)")]
  [TestCase(Twice, "l", "x", "x2 1", TestName = "{m}(Twice, x)")]
  [TestCase(Also, "also1", "ab", "ab 1", TestName = "{m}(Also, ab)")]
  [TestCase(Also, "also1", "", "null 0", TestName = "{m}(Also, empty)")]
  [TestCase(Also, "also1", "x", "x 1", TestName = "{m}(Also, x)")]
  [TestCase(SmartCast, "smart", "ab", "ab", TestName = "{m}(SmartCast, ab)")]
  [TestCase(SmartCast, "smart", "", "n", TestName = "{m}(SmartCast, empty)")]
  [TestCase(SmartCast, "smart", "x", "x", TestName = "{m}(SmartCast, x)")]
  [TestCase(NotNullCall, "value", "ab", "2", TestName = "{m}(NotNullCall, ab)")]
  [TestCase(NotNullCall, "value", "", "3", TestName = "{m}(NotNullCall, empty)")]
  [TestCase(NotNullCall, "value", "x", "4", TestName = "{m}(NotNullCall, x)")]
  [TestCase(PreparedCache, "made", "ab", "t ab ab! 3", TestName = "{m}(PreparedCache, ab)")]
  [TestCase(PreparedCache, "made", "", "t null null 1", TestName = "{m}(PreparedCache, empty)")]
  [TestCase(PreparedCache, "made", "x", "t null x! 2", TestName = "{m}(PreparedCache, x)")]
  public void TheResultOfTheLambda_StaysNullable_AsUnderKotlinc(string source, string function, string argument, string expected)
    => Assert.That((string)IrInterpreter.InstantiateHosted(Import(source), new FixedHost([], _none)).Call(function, [argument])!, Is.EqualTo(expected));

  /// <summary>map of a lambda ending in a call of a nullable result: kotlinc's [null], a list of nullable elements, which the subset refuses by name and no longer unwraps.</summary>
  [Test]
  public void AListOfTheNullableResults_IsRefusedByName()
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", Imports + Map).Diagnostics), Does.Contain("a List<String?> of nullable elements is outside the imported subset"));

  [Test]
  public void InCSharp_TheResultOfTheLambda_StaysNullable() {
    var source = Imports + Statement + "\n" + Value + "\nfun f(): String = a(\"ab\") + \"|\" + a(\"\") + \"|\" + b(\"ab\")";
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var text = LegalizedCSharp.Emit(result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics)), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("ab 1|null 0|null 1"));
  }
}
