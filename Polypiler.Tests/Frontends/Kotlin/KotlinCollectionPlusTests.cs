using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>xs + x</c> and <c>xs + ys</c> of lists and sets (#2841): a new list, or a new set in insertion order,
/// of the left's elements in its order and then the element or the right's elements. The outcomes are
/// those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinCollectionPlusTests {

  private static string Run(string source, int a) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a]));
  }

  // List and element, list and list, set and set, set and element (one already in it), set and list, list
  // and set, a HashSet in the JVM's order, the left changed after.
  [TestCase("fun f(a: Int): String = (listOf(1, 2) + a).joinToString(\",\")", 1, "1,2,1")]
  [TestCase("fun f(a: Int): String = (listOf(a) + listOf(2, 3)).joinToString(\",\")", 3, "3,2,3")]
  [TestCase("fun f(a: Int): String = (setOf(\"a\", \"b\") + setOf(\"b\", \"c$a\")).joinToString(\",\")", 1, "a,b,c1")]
  [TestCase("fun f(a: Int): String = (setOf(3, 1) + a).joinToString(\",\")", 1, "3,1")]
  [TestCase("fun f(a: Int): String = (setOf(3, 1) + a).joinToString(\",\")", 4, "3,1,4")]
  [TestCase("fun f(a: Int): String = (setOf(1) + listOf(1, a, a)).joinToString(\",\")", 3, "1,3")]
  [TestCase("fun f(a: Int): String = (listOf(a, a) + setOf(a, 2)).joinToString(\",\")", 1, "1,1,1,2")]
  [TestCase("fun f(a: Int): String = (hashSetOf(10, 3, 7) + a).joinToString(\",\")", 1, "10,3,7,1")]
  [TestCase("fun f(a: Int): String = (hashSetOf(10, 3, 7) + a).joinToString(\",\")", 3, "10,3,7")]
  [TestCase("fun f(a: Int): String {\n  val xs = mutableListOf(a)\n  val ys = xs + 5\n  xs.add(9)\n  return xs.joinToString(\",\") + \"/\" + ys.joinToString(\",\")\n}", 3, "3,9/3,5")]
  public void ThePlus_IsANewCollection(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  /// <summary>A list of another element type on the right, which Kotlin makes a <c>List&lt;Any&gt;</c>, is refused.</summary>
  [Test]
  public void ElementsOfAnotherType_AreRefused() {
    var result = KotlinFrontend.Import("Snippet.kt", "fun f(a: Int): Int = (listOf(listOf(1)) + listOf(a, 2)).size");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("which Kotlin makes a collection of their common supertype"), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
