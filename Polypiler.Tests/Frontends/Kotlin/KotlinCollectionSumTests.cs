using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>sum()</c> of lists and sets (#4310): the elements added in their order, in <c>Int</c> for bytes and shorts,
/// wrapping as Kotlin's integers do. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinCollectionSumTests {

  private const string Sums = "fun f(): String = \"${listOf(1, 2, 3).sum()} ${emptyList<Int>().sum()} ${listOf(Int.MAX_VALUE, 1).sum()} "
    + "${listOf(1L shl 40, 1L).sum()} ${listOf(0.1, 0.2).sum()} ${listOf<Byte>(100, 100).sum()} ${setOf(1, 2).sum()}\"\n";

  private const string Expected = "6 0 -2147483648 1099511627777 0.30000000000000004 200 3";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [Test]
  public void SumOfListsAndSets_IsKotlins()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Sums), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  // Boundaries and classes of elements: a Long that wraps, rounding in the order of the elements, the sign of zero, a Float kept a Float, sets of each width, no element.
  [TestCase("listOf(Long.MAX_VALUE, 1L).sum()", "-9223372036854775808")]
  [TestCase("listOf(1e16, 1.0, -1e16).sum()", "0.0")]
  [TestCase("1.0 / listOf(-0.0, -0.0).sum()", "Infinity")]
  [TestCase("listOf(Double.NaN, 1.0).sum()", "NaN")]
  [TestCase("emptyList<Double>().sum()", "0.0")]
  [TestCase("listOf(16777216f, 1f, 1f).sum()", "1.6777216E7")]
  [TestCase("listOf<Short>(32767, 32767, -1).sum()", "65533")]
  [TestCase("setOf<Byte>(100, 101).sum()", "201")]
  [TestCase("mutableSetOf(5L, 6L).sum()", "11")]
  [TestCase("emptySet<Int>().sum()", "0")]
  // Collections other calls give, and the arrays' function beside the lists'.
  [TestCase("mapOf(\"a\" to 1, \"b\" to 2).values.sum()", "3")]
  [TestCase("listOf(1, 2, 3, 4, 5).chunked(2).map { it.sum() }.sum()", "15")]
  [TestCase("listOf(1, 2).sum() * 10 + intArrayOf(3, 4).sum()", "37")]
  public void SumOfTheClassesOfElements_IsKotlins(string expression, string expected) {
    var module = Import($"fun f(): String = \"${{{expression}}}\"\n");
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.Multiple(() => {
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [])), Is.EqualTo(expected));
      Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(expected));
    });
  }

  [Test]
  public void AnExtensionOfTheFileNamedSum_IsCalledForItsReceiverOnly() {
    var module = Import("fun List<Int>.sum(): Int = 42\nfun f(): String = \"${listOf(1, 2).sum()} ${setOf(1, 2).sum()} ${listOf(1L, 2L).sum()}\"\n");
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [])), Is.EqualTo("42 3 3"));
  }

  [TestCase("fun f(): UInt = listOf(1u, 2u).sum()")]
  [TestCase("fun f(): UInt = listOf<UByte>(200u, 100u).sum()")]
  [TestCase("fun f(): Int = listOf(1, 2).asSequence().sum()")]
  public void TheOutOfScopeForms_AreRefused(string source)
    => Assert.That(KotlinFrontend.Import("Snippet.kt", source).Module, Is.Null);

  [Test]
  public void InCSharp_SumOfListsAndSetsIsKotlins() {
    var text = LegalizedCSharp.Emit(Import(Sums), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }
}
