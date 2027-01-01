using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A trailing lambda is the argument of the last parameter (#4353), however many defaults the positional arguments
/// before it leave out: of a function of the file, after a <c>vararg</c>, of a method with a receiver lambda, of a local
/// function. The outcomes are those of <c>kotlinc</c> 2.4.21 on Temurin 27.
/// </summary>
[TestFixture]
public sealed class KotlinTrailingLambdaLastTests {

  private const string Calls = "fun g(first: () -> Int = { 1 }, last: () -> Int = { 2 }): String = \"${first()} ${last()}\"\n\nfun run(name: String, times: Int = 2, loud: Boolean = false, body: (Int) -> String = { \"none\" }): String {\n    var text = name\n    for (i in 0 until times) text += body(i)\n    return if (loud) text.uppercase() else text\n}\n\nfun pick(flag: Boolean = true, block: () -> Int): Int = if (flag) block() else -1\n\nfun v(vararg xs: Int, last: () -> Int): Int {\n    var total = 0\n    for (x in xs) total += x\n    return total * 100 + last()\n}\n\nclass Uniforms {\n    var text = \"\"\n    fun set(name: String, x: Int) { text += \"$name=$x;\" }\n}\n\nclass Passes {\n    var log = \"\"\n    fun draw(fragment: String, into: Int, extra: List<Int> = emptyList(), nearest: Boolean = false, scale: Int = 1, uniforms: Uniforms.() -> Unit = {}): Int {\n        val u = Uniforms()\n        u.uniforms()\n        log += \"$fragment/$into/${extra.size}/$nearest/$scale/${u.text}\"\n        return into * scale\n    }\n}\n\nfun f(): String {\n    val a = 4\n    val out = mutableListOf<String>()\n    out.add(g { a * 10 })\n    out.add(run(\"x\") { \"<$it>\" } + \" \" + run(\"y\", a) { \"[$it]\" } + \" \" + run(\"z\", 1, true) { \"q$it\" })\n    out.add(\"${pick { a * 3 }}\")\n    out.add(\"${v(1, 2) { 7 }} ${v { a }}\")\n    val p = Passes()\n    val drawn = p.draw(\"blend\", a, listOf(1, 2)) { set(\"w\", a) }\n    val plain = p.draw(\"copy\", 2) { set(\"u\", 1) }\n    out.add(\"$drawn $plain ${p.log}\")\n    fun local(n: Int = 5, body: (Int) -> Int = { it }): Int = body(n) + a\n    out.add(\"${local { it * 2 }} ${local(1) { it - 1 }} ${local()}\")\n    return out.joinToString(\"|\")\n}\n\n";

  private const string Expected = "1 40|x<0><1> y[0][1][2][3] ZQ0|12|307 4|4 2 blend/4/2/false/1/w=4;copy/2/0/false/1/u=1;|14 4 9";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // Two defaulted function parameters, the trailing lambda the second's; defaults skipped before a function parameter;
  // none skipped; after a vararg, with and without its elements; a method whose receiver lambda follows three defaults;
  // a local function with a default before its function parameter.
  [Test]
  public void ATrailingLambda_IsTheLastParametersArgument()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Calls), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  [Test]
  public void InCSharp_ATrailingLambdaIsTheLastParametersArgument() {
    var text = LegalizedCSharp.Emit(Import(Calls), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }

  // The call that compiled silently to "40 2" before: the lambda on the first of two defaulted function parameters.
  [Test]
  public void ATrailingLambda_AfterTwoDefaultedFunctionParameters_IsTheLastOnes()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import("fun g(first: () -> Int = { 1 }, last: () -> Int = { 2 }): String = \"${first()} ${last()}\"\nfun f(): String = g { 40 }"), new PrototypeCall("f", [])), Is.EqualTo("1 40"));
}
