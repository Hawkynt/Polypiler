using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>m.mapValues { … }</c> (#2798): a new map in the order of insertion, the keys in the source's order
/// with the lambda's values of their entries, each entry an instance with <c>key</c> and <c>value</c>
/// written <c>key=value</c>. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinMapValuesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  private const string Map = "val m = mutableMapOf(2 to 20, 1 to 10); m[a] = a; ";
  private const string Doubled = "fun f(a: Int): String { " + Map + "return \"${m.mapValues { it.value * 2 }}\" }";
  private const string Keyed = "fun f(a: Int): String { " + Map + "return \"${m.mapValues { \"${it.key}:${it.value}\" }}\" }";
  private const string Destructured = "fun f(a: Int): String { " + Map + "return \"${m.mapValues { (k, v) -> k + v }}\" }";
  private const string Named = "fun f(a: Int): String { " + Map + "return \"${m.mapValues { e -> e.value - e.key }}\" }";
  private const string Empty = "fun f(a: Int): String { val m = mutableMapOf<Int, Int>(); if (a > 0) m[a] = a; return \"${m.mapValues { it.value }}\" }";
  private const string Hashed = "fun f(a: Int): String { val h = HashMap<String, Int>(); h[\"b\"] = 1; h[\"a$a\"] = 2; h[\"c\"] = 3; return \"${h.mapValues { it.value + 1 }}\" }";
  private const string Entry = "fun f(a: Int): String { val m = mutableMapOf(2 to \"x\"); m[a] = \"y\"; return \"${m.mapValues { \"$it\" }}\" }";

  // it.value, it.key, a destructured and a named parameter, an empty map, a HashMap in the JVM's order, the text of an entry.
  [TestCase(Doubled, 0, "{2=40, 1=20, 0=0}")]
  [TestCase(Doubled, 1, "{2=40, 1=2}")]
  [TestCase(Keyed, 3, "{2=2:20, 1=1:10, 3=3:3}")]
  [TestCase(Destructured, 0, "{2=22, 1=11, 0=0}")]
  [TestCase(Destructured, 1, "{2=22, 1=2}")]
  [TestCase(Named, 3, "{2=18, 1=9, 3=0}")]
  [TestCase(Empty, 0, "{}")]
  [TestCase(Empty, 3, "{3=3}")]
  [TestCase(Hashed, 0, "{b=2, c=4, a0=3}")]
  [TestCase(Hashed, 1, "{a1=3, b=2, c=4}")]
  [TestCase(Hashed, 3, "{b=2, a3=3, c=4}")]
  [TestCase(Entry, 0, "{2=2=x, 0=0=y}")]
  [TestCase(Entry, 1, "{2=2=x, 1=1=y}")]
  public void MapValues_IsANewMapInTheOrderOfTheSource(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  private const string Twice = "fun f(a: Int): String { " + Map + "return \"${m.mapValues { it.value * 2 }.mapValues { (k, v) -> k + v }}\" }";
  private const string Thrice = "fun f(a: Int): String { " + Map + "return \"${m.mapValues { it.value + 1 }.mapValues { it.value * 2 }.mapValues { \"${it.key}:${it.value}\" }}\" }";

  // A mapValues of a mapValues: the map its receiver makes is made before its loop, not inside the lambda's body.
  [TestCase(Twice, 0, "{2=42, 1=21, 0=0}")]
  [TestCase(Twice, 1, "{2=42, 1=3}")]
  [TestCase(Twice, 3, "{2=42, 1=21, 3=9}")]
  [TestCase(Thrice, 0, "{2=2:42, 1=1:22, 0=0:2}")]
  [TestCase(Thrice, 1, "{2=2:42, 1=1:4}")]
  [TestCase(Thrice, 3, "{2=2:42, 1=1:22, 3=3:8}")]
  public void AChainOfMapValues_MapsEachMapOnce(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  /// <summary>The result is a map in the order of insertion, also of a HashMap's values.</summary>
  [Test]
  public void TheResult_KeepsTheOrderOfInsertion() {
    var module = Import("fun f(a: Int): Int { val h = HashMap<String, Int>(); h[\"a$a\"] = a; val n = h.mapValues { it.value + 1 }; var t = 0; for (v in n.values) t += v; for (k in h.keys) t += k.length; return t }");
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [2])), Is.EqualTo("5"));
  }

  /// <summary>A safe call of a nullable map is the call of the map it holds.</summary>
  [TestCase(1, "1")]
  [TestCase(0, "0")]
  public void ASafeCall_MapsTheMapItHolds(int a, string expected)
    => Assert.That(Run("fun f(a: Int): Int { val m: Map<Int, Int>? = if (a > 0) mapOf(1 to 2) else null; return m?.mapValues { it.value }?.size ?: 0 }", a), Is.EqualTo(expected));

  /// <summary>A safe call of a map that is never null is the call.</summary>
  [Test]
  public void ASafeCallOfAMapNeverNull_IsTheCall()
    => Assert.That(Run("fun f(a: Int): Int { val m = mutableMapOf(1 to 2); return m?.mapValues { it.value }?.size ?: 0 }", 0), Is.EqualTo("1"));

  // A lambda of two parameters.
  [TestCase("fun f(a: Int): Int { val m = mutableMapOf(1 to 2); return m.mapValues { k, v -> v }.size }")]
  public void WhatTheSubsetLacks_IsRefused(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics, Is.Not.Empty);
    });
  }

}
