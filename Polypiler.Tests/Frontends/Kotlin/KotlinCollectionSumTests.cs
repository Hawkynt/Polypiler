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

  [TestCase("fun f(): UInt = listOf(1u, 2u).sum()")]
  public void TheOutOfScopeForms_AreRefused(string source)
    => Assert.That(KotlinFrontend.Import("Snippet.kt", source).Module, Is.Null);

  [Test]
  public void InCSharp_SumOfListsAndSetsIsKotlins() {
    var text = LegalizedCSharp.Emit(Import(Sums), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }
}
