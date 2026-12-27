using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>m.keys</c> and <c>m.values</c> read by a call (#2797): a new list of the part in the map's order,
/// which is all the call sees of the view; a view held or written through is refused. The outcomes are
/// those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinMapViewsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  private const string First = "fun f(a: Int): Int { val m = mutableMapOf(2 to 20, 1 to 10); m[a] = a; return m.values.first() }";
  private const string Joined = "fun f(a: Int): String { val m = mutableMapOf(3 to \"c\", 1 to \"a\"); m[a] = \"x\"; return m.keys.joinToString(\",\") }";
  private const string Size = "fun f(a: Int): Int { val m = mutableMapOf(3 to \"c\", 1 to \"a\"); m[a] = \"x\"; return m.keys.size }";
  private const string Empty = "fun f(a: Int): String { val m = mutableMapOf<Int, Int>(); if (a > 0) m[a] = a; return \"${m.values.firstOrNull()}\" }";
  private const string Hashed = "fun f(a: Int): String { val m = HashMap<String, Int>(); m[\"b\"] = 1; m[\"a$a\"] = 2; m[\"c\"] = 3; return m.keys.toList().joinToString(\",\") }";
  private const string Lambda = "fun f(a: Int): Int { val m = mutableMapOf(1 to 5, 2 to 7); return if (m.values.any { it > a }) 1 else 0 }";

  // The first value, the keys joined, their count; an empty map; a HashMap in the JVM's order; a call with a lambda.
  [TestCase(First, 0, "20")]
  [TestCase(First, 3, "20")]
  [TestCase(Joined, 0, "3,1,0")]
  [TestCase(Joined, 1, "3,1")]
  [TestCase(Size, 0, "3")]
  [TestCase(Size, 3, "2")]
  [TestCase(Empty, 0, "null")]
  [TestCase(Empty, 3, "3")]
  [TestCase(Hashed, 0, "b,c,a0")]
  [TestCase(Hashed, 1, "a1,b,c")]
  [TestCase(Hashed, 3, "b,a3,c")]
  [TestCase(Lambda, 0, "1")]
  [TestCase(Lambda, 7, "0")]
  public void APartReadByACall_IsCopiedInTheOrderOfTheMap(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A view held, one written through, one whose iterator is taken, the entries.
  [TestCase("fun f(a: Int): Int { val m = mutableMapOf(1 to 2); val ks = m.keys; return ks.size }")]
  [TestCase("fun f(a: Int): Int { val m = mutableMapOf(1 to 2); m.keys.remove(a); return m.size }")]
  [TestCase("fun f(a: Int): Int { val m = mutableMapOf(1 to 2); return if (m.values.iterator().hasNext()) 1 else 0 }")]
  [TestCase("fun f(a: Int): Int { val m = mutableMapOf(1 to 2); return m.entries.size }")]
  public void AViewTheCopyWouldNotFollow_IsRefused(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Some.EqualTo(KotlinFrontend.MemoryCode), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
