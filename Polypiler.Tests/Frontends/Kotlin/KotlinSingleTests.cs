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
/// <c>single()</c> and <c>singleOrNull()</c> of lists and arrays (#4306): the one element, the exceptions of an empty
/// one and of one with more, and <c>null</c> for both. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinSingleTests {

  private const string Tried = "fun tryIt(block: () -> String): String = try { block() } catch (e: NoSuchElementException) { \"NoSuchElementException: ${e.message}\" } catch (e: IllegalArgumentException) { \"IllegalArgumentException: ${e.message}\" }\n";

  private const string Lists = Tried
    + "fun f(): String {\n  val one = listOf(ByteArray(2))\n"
    + "  return \"${listOf(7).single()} ${one.single().size} ${tryIt { \"${emptyList<Int>().single()}\" }} ${tryIt { \"${listOf(1, 2).single()}\" }} \" +\n"
    + "    \"${listOf(7).singleOrNull()} ${emptyList<Int>().singleOrNull()} ${listOf(1, 2).singleOrNull()} ${listOf(\"a\").single()}\"\n}\n";

  private const string ListsExpected = "7 2 NoSuchElementException: List is empty. IllegalArgumentException: List has more than one element. 7 null null a";

  private const string Arrays = Tried
    + "fun f(): String = \"${intArrayOf(5).single()} ${intArrayOf().singleOrNull()} ${tryIt { \"${intArrayOf().single()}\" }} ${tryIt { \"${intArrayOf(1, 2).single()}\" }} ${arrayOf(\"x\").single()}\"\n";

  private const string ArraysExpected = "5 null NoSuchElementException: Array is empty. IllegalArgumentException: Array has more than one element. x";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", []));

  [Test]
  public void SingleOfLists_IsKotlins() => Assert.That(Run(Lists), Is.EqualTo(ListsExpected));

  [Test]
  public void SingleOfArrays_IsKotlins() => Assert.That(Run(Arrays), Is.EqualTo(ArraysExpected));

  // The receiver is evaluated once.
  [Test]
  public void TheReceiver_IsEvaluatedOnce()
    => Assert.That(Run("var n = 0\nfun l(): List<Int> { n++; return listOf(4) }\nfun f(): String = \"${l().single()} ${l().singleOrNull()} $n\""), Is.EqualTo("4 4 2"));

  [TestCase("fun f(): Int = listOf(1, 2).single { it > 1 }")]
  [TestCase("fun f(): Int = setOf(1).single()")]
  public void TheOutOfScopeForms_AreRefused(string source)
    => Assert.That(KotlinFrontend.Import("Snippet.kt", source).Module, Is.Null);

  [TestCase(Lists, ListsExpected)]
  [TestCase(Arrays, ArraysExpected)]
  public void InCSharp_SingleIsKotlins(string source, string expected) {
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(expected));
  }
}
