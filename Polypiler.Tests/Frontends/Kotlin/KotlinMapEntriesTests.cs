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
/// <c>m.entries</c> read by a call (#4243): a new list of the map's entries in its order, each the entry
/// class with <c>key</c> and <c>value</c> (#2798), as <c>keys</c> and <c>values</c> are read (#2797).
/// The outcomes are those of <c>kotlinc</c> 2.4.21 on the JDK.
/// </summary>
[TestFixture]
public sealed class KotlinMapEntriesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  private const string Sorted = "fun f(a: Int): String { val m = mutableMapOf(3 to \"c\", 1 to \"a\"); m[a] = \"x\"; return m.entries.sortedBy { it.key }.joinToString(\",\") { \"${it.key}${it.value}\" } }";
  private const string Destructured = "fun f(a: Int): String { val m = linkedMapOf(720 to 12, 480 to 7); m[a] = a; return m.entries.joinToString(\";\") { (h, ms) -> \"$h=$ms\" } }";
  private const string Hashed = "fun f(a: Int): String { val m = HashMap<Int, String>(); m[30] = \"x\"; m[a] = \"y\"; m[17] = \"z\"; return m.entries.joinToString(\",\") { \"${it.key}${it.value}\" } }";
  private const string Linked = "fun f(a: Int): String { val m = LinkedHashMap<Int, String>(); m[30] = \"x\"; m[a] = \"y\"; m[17] = \"z\"; return m.entries.joinToString(\",\") { \"${it.key}${it.value}\" } }";
  private const string Plain = "fun f(a: Int): String { val m = mutableMapOf(3 to \"c\", 1 to \"a\"); m[a] = \"x\"; return m.entries.joinToString() }";
  private const string Empty = "fun f(a: Int): String { val m = mutableMapOf<Int, Int>(); if (a > 0) m[a] = a; return \"${m.entries.firstOrNull()}\" }";
  private const string Size = "fun f(a: Int): Int { val m = mutableMapOf(1 to 2); m[a] = a; return m.entries.size }";
  private const string Filtered = "fun f(a: Int): Int { val m = mutableMapOf(1 to 5, 2 to 7, 3 to 9); return m.entries.filter { it.value > a }.map { it.key }.fold(0) { s, k -> s + k } }";
  private const string Descending = "fun f(a: Int): String { val m = mutableMapOf(1 to 5, 2 to 9, 3 to 7); m[4] = a; return m.entries.sortedByDescending { it.value }.joinToString(\",\") { \"${it.key}\" } }";

  // OggChapters' sort by the key; NeuralInterpolation's destructured text; a HashMap in the JVM's order and a
  // LinkedHashMap in the order of insertion, a key put again keeping its place; the entries' text; an empty map; the size;
  // a filter and a map; a sort by the value descending, ties in the map's order.
  [TestCase(Sorted, 0, "0x,1a,3c")]
  [TestCase(Sorted, 1, "1x,3c")]
  [TestCase(Destructured, 1, "720=12;480=7;1=1")]
  [TestCase(Destructured, 720, "720=720;480=7")]
  [TestCase(Hashed, 1, "1y,17z,30x")]
  [TestCase(Hashed, 46, "17z,30x,46y")]
  [TestCase(Hashed, 30, "17z,30y")]
  [TestCase(Linked, 1, "30x,1y,17z")]
  [TestCase(Linked, 46, "30x,46y,17z")]
  [TestCase(Linked, 30, "30y,17z")]
  [TestCase(Plain, 0, "3=c, 1=a, 0=x")]
  [TestCase(Plain, 1, "3=c, 1=x")]
  [TestCase(Empty, 0, "null")]
  [TestCase(Empty, 3, "3=3")]
  [TestCase(Size, 1, "1")]
  [TestCase(Size, 3, "2")]
  [TestCase(Filtered, 0, "6")]
  [TestCase(Filtered, 6, "5")]
  [TestCase(Filtered, 9, "0")]
  [TestCase(Descending, 8, "2,4,3,1")]
  [TestCase(Descending, 1, "2,3,1,4")]
  public void TheEntriesReadByACall_AreCopiedInTheOrderOfTheMap(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A view held, one written through, one whose iterator is taken.
  [TestCase("fun f(a: Int): Int { val m = mutableMapOf(1 to 2); val es = m.entries; return es.size }")]
  [TestCase("fun f(a: Int): Int { val m = mutableMapOf(1 to 2); m.entries.clear(); return m.size }")]
  [TestCase("fun f(a: Int): Int { val m = mutableMapOf(1 to 2); return if (m.entries.iterator().hasNext()) 1 else 0 }")]
  public void AViewTheCopyWouldNotFollow_IsRefused(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Some.EqualTo(KotlinFrontend.MemoryCode), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  [Test]
  public void InCSharp_TheEntriesAreKotlins() {
    var source = Sorted.Replace("fun f(", "fun g(") + "\n" + Destructured.Replace("fun f(", "fun h(") + "\nfun f(): String = g(0) + \"|\" + h(1)";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("0x,1a,3c|720=12;480=7;1=1"));
  }
}
