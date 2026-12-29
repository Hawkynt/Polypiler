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
/// <c>vararg</c> parameters of primitive arrays (#4322): an array of the arrays, gathered in order, empty for none, a
/// spread of <c>arrayOf(…)</c> passed as it is. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinVarargArraysTests {

  private const string Joined = "class T {\n  private fun concat(vararg parts: ByteArray): ByteArray = parts.fold(ByteArray(0)) { acc, p -> acc + p }\n  private fun floats(vararg parts: FloatArray): FloatArray {\n    val out = FloatArray(parts.sumOf { it.size })\n    var at = 0\n    for (p in parts) { p.copyInto(out, at); at += p.size }\n    return out\n  }\n  fun g(): String {\n    val a = byteArrayOf(1, 2)\n    val b = byteArrayOf(3)\n    return \"${concat(a, b).joinToString(\",\")} ${concat().size} ${concat(*arrayOf(b, a)).joinToString(\",\")} ${floats(floatArrayOf(1f), floatArrayOf(2f, 3f)).joinToString(\",\")} ${floats().size}\"\n  }\n}\nfun f(): String = T().g()\n";

  private const string Expected = "1,2,3 0 3,1,2 1.0,2.0,3.0 0";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // Two arrays, none, a spread; FloatArray through a loop and copyInto, none.
  [Test]
  public void VarargsOfArrays_AreKotlins()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Joined), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  // A BooleanArray, whose elements the IR copies one by one, and two empty ones.
  [TestCase(1, "true,false,true 0")]
  [TestCase(0, "true,false,false 0")]
  public void PlusOfTruthValues_IsKotlins(int a, string expected) {
    var module = Import("fun f(a: Int): String = (booleanArrayOf(true) + booleanArrayOf(false, a > 0)).joinToString(\",\") + \" \" + (booleanArrayOf() + booleanArrayOf()).size");
    Assert.Multiple(() => {
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a])), Is.EqualTo(expected));
      var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
      Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [a]), Is.EqualTo(expected), text);
    });
  }

  [TestCase("fun g(vararg xs: List<Int>): Int = xs.size\nfun f(): Int = g(listOf(1))", "a vararg parameter of")]
  [TestCase("fun g(vararg xs: IntArray): Int = xs.size\nfun f(a: Array<IntArray>): Int = g(*a)", "a spread into a vararg of arrays")]
  public void TheOutOfScopeForms_AreRefusedByName(string source, string message)
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.Message)), Does.Contain(message));

  [Test]
  public void InCSharp_VarargsOfArraysAreKotlins() {
    var text = LegalizedCSharp.Emit(Import(Joined), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }
}
