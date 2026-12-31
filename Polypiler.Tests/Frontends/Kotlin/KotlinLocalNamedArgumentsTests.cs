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
/// Named arguments of a local function in a member of a class (#4305), which is a function value of the member:
/// each goes to the parameter of its name, evaluated in the order it stands in. The outcomes are those of
/// <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinLocalNamedArgumentsTests {

  private const string Member = "class T(val base: Int) {\n  fun g(): String {\n"
    + "    fun f(k: Int, s: Boolean) = if (s) k + base else -k\n    fun h(a: Int, b: Int) = a * 10 + b\n"
    + "    return \"${f(1, s = false)} ${f(k = 2, s = true)} ${h(b = 1, a = 2)} ${h(3, b = 4)}\"\n  }\n}\n"
    + "fun f(): String = T(100).g()\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Messages(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.Message));

  private static string Local(string call) => "class T {\n  fun g(): Int {\n    fun h(a: Int, b: Int) = a * 10 + b\n    return " + call + "\n  }\n}\n";

  // One named in its place, all named, named out of order, positional then named.
  [Test]
  public void NamedArguments_AreKotlins()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Member), new PrototypeCall("f", [])), Is.EqualTo("-1 102 21 34"));

  // Out of order, the arguments are evaluated as they stand.
  [Test]
  public void NamedOutOfOrder_AreEvaluatedAsTheyStand() {
    var source = "class T {\n  var log = \"\"\n  private fun v(x: Int): Int { log += x; return x }\n"
      + "  fun g(): String {\n    fun h(a: Int, b: Int) = a * 10 + b\n    val r = h(b = v(1), a = v(2))\n    return \"$r $log\"\n  }\n}\nfun f(): String = T().g()\n";
    Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [])), Is.EqualTo("21 12"));
  }

  [Test]
  public void InAnOverloadChoice_ItTranslates() {
    var source = "fun a(m: String, x: IntArray, y: IntArray) = 1\nfun a(m: String, x: ByteArray, y: ByteArray) = 2\n"
      + "class T {\n  fun g(): Int {\n    fun run(k: Int, s: Boolean) = IntArray(k)\n    return a(\"m\", IntArray(1), run(1, s = false))\n  }\n}\nfun f(): Int = T().g()\n";
    Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [])), Is.EqualTo("1"));
  }

  [TestCase("h(c = 1, a = 2)", "the local function has no parameter 'c'")]
  [TestCase("h(a = 1, a = 2)", "the argument 'a' is given twice")]
  [TestCase("h(b = 1, 2)", "a positional argument after a named one out of its place")]
  [TestCase("h(a = 1)", "a local function of 2 parameters takes an argument for each")]
  [TestCase("h(1, b = 2, 3)", "a local function of 2 parameters takes an argument for each")]
  public void WrongNamedArguments_AreRefusedByName(string call, string message)
    => Assert.That(Messages(Local(call)), Does.Contain(message));

  [Test]
  public void InCSharp_NamedArgumentsAreKotlins() {
    var text = LegalizedCSharp.Emit(Import(Member), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("-1 102 21 34"));
  }
}
