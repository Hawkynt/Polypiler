using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>m + (k to v)</c> (#2799): a new map in the order of insertion, the map's entries in its order and then
/// the pair, whose key keeps its place where the map has it; the map itself unchanged. The outcomes are
/// those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinMapPlusTests {

  private static string Run(string source, int a) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a]));
  }

  private const string New = "fun f(a: Int): String { val m = mapOf(1 to \"a\"); return \"${m + (a to \"b\")}\" }";
  private const string Chained = "fun f(a: Int): String { val m = mapOf(1 to \"a\", 2 to \"b\"); val n = m + (a to \"c\") + Pair(9, \"z\"); return \"$n $m\" }";
  private const string Empty = "fun f(a: Int): String { val m = mapOf<Int, String>(); return \"${m + (a to \"x\")}\" }";
  private const string Hashed = "fun f(a: Int): String { val h = HashMap<String, Int>(); h[\"b\"] = 1; h[\"a$a\"] = 2; h[\"c\"] = 3; return \"${h + (\"d\" to 4)}\" }";

  // A new key and one present, chained with Pair and the source unchanged, an empty map, a HashMap in the JVM's order.
  [TestCase(New, 0, "{1=a, 0=b}")]
  [TestCase(New, 1, "{1=b}")]
  [TestCase(Chained, 0, "{1=a, 2=b, 0=c, 9=z} {1=a, 2=b}")]
  [TestCase(Chained, 1, "{1=c, 2=b, 9=z} {1=a, 2=b}")]
  [TestCase(Empty, 3, "{3=x}")]
  [TestCase(Hashed, 0, "{b=1, c=3, a0=2, d=4}")]
  [TestCase(Hashed, 1, "{a1=2, b=1, c=3, d=4}")]
  [TestCase(Hashed, 3, "{b=1, a3=2, c=3, d=4}")]
  public void MapPlusPair_IsANewMap(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A map plus a map, a map plus a pair of other types.
  [TestCase("fun f(a: Int): Int { val m = mapOf(1 to 2); return (m + mapOf(a to 3)).size }")]
  [TestCase("fun f(a: Int): Int { val m = mapOf(1 to 2); return (m + (\"x\" to a)).size }")]
  public void WhatTheSubsetLacks_IsRefused(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Some.EqualTo(KotlinFrontend.ScalarCode).Or.Some.EqualTo(KotlinFrontend.TypeCode), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
