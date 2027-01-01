using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>flatMap { … }</c> (#2842): a new list of the elements of each list or set the lambda gives, in order.
/// The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinFlatMapTests {

  private static string Run(string source, int a) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a]));
  }

  private const string Names = "fun f(a: Int): String = (1..a).flatMap { listOf(\"C$it\", \"L$it\") }.joinToString(\",\")";
  private const string Offsets = "fun f(a: Int): Int = (-1..1).flatMap { dy -> (-a..a).map { it to dy } }.size";
  private const string Codes = "fun f(a: Int): String = listOf(\"ab\", \"\", \"c$a\").flatMap { s -> s.map { it.code } }.joinToString(\",\")";
  private const string Sets = "fun f(a: Int): String = listOf(a, 2, a).flatMap { setOf(it, it * 2) }.joinToString(\",\")";
  private const string Empty = "fun f(a: Int): String = listOf<Int>().flatMap { listOf(it, a) }.joinToString(\",\")";

  // A range to lists of strings, empty and not; nested ranges to pairs; strings to their codes, one empty; lambdas giving sets; an empty list.
  [TestCase(Names, 0, "")]
  [TestCase(Names, 2, "C1,L1,C2,L2")]
  [TestCase(Offsets, 0, "3")]
  [TestCase(Offsets, 2, "15")]
  [TestCase(Codes, 0, "97,98,99,48")]
  [TestCase(Sets, 0, "0,2,4,0")]
  [TestCase(Sets, 2, "2,4,2,4,2,4")]
  [TestCase(Empty, 2, "")]
  public void TheElementsOfEach_AreTheList(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  /// <summary>A lambda that gives an array, no list or set, is refused.</summary>
  [Test]
  public void ALambdaGivingAnArray_IsRefused() {
    var result = KotlinFrontend.Import("Snippet.kt", "fun f(a: Int): Int = listOf(a).flatMap { intArrayOf(it) }.size");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("flatMap of a lambda that gives"), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
