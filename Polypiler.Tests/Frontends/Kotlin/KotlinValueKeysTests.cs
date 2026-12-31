using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Keys of data classes, pairs and triples compared by value (#2817): in a map or a set of the order of insertion, and in a
/// <c>HashMap</c> or <c>HashSet</c> whose order nothing reads, a key is found by an equal instance as Kotlin's
/// <c>equals</c> and <c>hashCode</c> find it. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinValueKeysTests {

  private const string Keys = "data class P(val a: Int, val b: Int)\ndata class N(val name: String, val p: P)\ndata class D(val x: Double)\ndata class L(val xs: List<Int>)\n\nfun f(): String {\n    val out = mutableListOf<String>()\n    val m = mutableMapOf(P(1, 2) to \"a\")\n    m[P(3, 4)] = \"b\"\n    m[P(1, 2)] = \"c\"\n    out.add(\"${m.size} ${m[P(1, 2)]} ${m[P(3, 4)]} ${m[P(5, 6)]} ${P(1, 2) in m} ${m.keys.first().a}\")\n    val s = (0 until 7).map { P(it % 3, it % 2) }.toSet()\n    out.add(\"${s.size} ${P(2, 0) in s} ${P(2, 2) in s} ${s.joinToString(\",\") { \"${it.a}${it.b}\" }}\")\n    val nested = mutableMapOf(N(\"x\", P(1, 1)) to 1, N(\"y\", P(0, 2)) to 2, N(\"x\", P(1, 1)) to 3)\n    out.add(\"${nested.size} ${nested[N(\"x\", P(1, 1))]} ${nested.keys.joinToString(\",\") { it.name }}\")\n    val tri = linkedSetOf(Triple(1, \"a\", true), Triple(1, \"a\", true), Triple(2, \"b\", false))\n    out.add(\"${tri.size} ${tri.map { it.second }.joinToString(\"\")}\")\n    val ds = HashSet<D>()\n    for (x in listOf(0.0, -0.0, Double.NaN, Double.NaN, 1.5)) ds.add(D(x))\n    out.add(\"${ds.size} ${ds.contains(D(Double.NaN))} ${ds.contains(D(-0.0))} ${ds.contains(D(2.0))}\")\n    val counts = mutableMapOf<Pair<String, Int>, Int>()\n    for (w in listOf(\"a\", \"b\", \"a\", \"c\", \"a\", \"b\")) counts[w to w.length] = (counts[w to w.length] ?: 0) + 1\n    out.add(\"${counts[\"a\" to 1]} ${counts[\"b\" to 1]} ${counts[\"c\" to 1]} ${counts.keys.joinToString(\",\") { it.first }}\")\n    val ls = mutableSetOf(L(listOf(1, 2)), L(listOf(1, 2)), L(listOf(2)))\n    out.add(\"${ls.size} ${L(listOf(2)) in ls}\")\n    val removed = mutableSetOf(1 to 1, 2 to 2)\n    removed.remove(1 to 1)\n    out.add(\"${removed.size} ${(2 to 2) in removed} ${(1 to 1) in removed}\")\n    return out.joinToString(\"|\")\n}\n";

  private const string Expected = "2 c b null true 1|6 true false 00,11,20,01,10,21|2 3 x,y|2 ab|4 true true false|3 2 1 a,b,c|2 true|1 true false";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Messages(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.Message));

  // A map of data class keys, a set made by toSet, a key holding a key, triples, a property of Double by its bits,
  // pairs counted, a property of a list by its elements, a removal.
  [Test]
  public void ValueKeys_AreKotlins()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Keys), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  [Test]
  public void InCSharp_ValueKeysAreKotlins() {
    var text = LegalizedCSharp.Emit(Import(Keys), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }

  // A data class that holds itself through a nullable property is a key by the fields of each level (#2817).
  private const string Linked = "data class Node(val v: Int, val next: Node?)\nfun f(a: Int): String = \"\" + setOf(Node(1, Node(a, null)), Node(1, Node(2, null))).size + \" \" + mapOf(Node(a, null) to \"x\")[Node(2, null)]";

  [TestCase(2, "1 x")]
  [TestCase(3, "2 null")]
  public void AKeyThatHoldsItsOwnClass_IsKotlins(int a, string expected) {
    var module = Import(Linked);
    Assert.Multiple(() => {
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a])), Is.EqualTo(expected));
      var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
      Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [a]), Is.EqualTo(expected), text);
    });
  }

  [Test]
  public void TheJavaScriptBackend_RefusesValueKeys() {
    var module = Import("data class P(val a: Int)\nfun f(a: Int): Int = setOf(P(a), P(1)).size\n");
    Assert.That(JavaScriptEmitter.Check(module, JavaScriptProfile.Default).Select(diagnostic => diagnostic.Message + " " + diagnostic.Cause),
      Has.Some.Contains("a map or a set keyed by value").And.Some.Contains("f"));
  }

  // A HashSet of them with a List whose order is read: the JVM's order of its hashCode, which the IR has not; a key of a class with an equals of its own.
  [TestCase("data class L(val xs: List<Int>)\nfun f(a: Int): String = hashSetOf(L(listOf(1)), L(listOf(a))).joinToString(\",\") { \"${it.xs}\" }", "enumerates in the order of their hashCode")]
  [TestCase("class Q(val a: Int) {\n  override fun equals(other: Any?): Boolean = other is Q && other.a == a\n  override fun hashCode(): Int = a\n}\nfun f(a: Int): Int = setOf(Q(a), Q(1)).size", "which Kotlin compares by equals and hashCode")]
  public void TheOutOfScopeKeys_AreRefusedByName(string source, string message)
    => Assert.That(Messages(source), Does.Contain(message));

  private const string Shapes = "sealed interface Sh\ndata class Ci(val r: Int) : Sh\ndata class Sq(val s: Int) : Sh\ndata object No : Sh\nopen class Ba(val t: Int)\ndata class De(val k: Int) : Ba(k)\n";

  // Properties and keys whose equality is more than one of numbers: the outcomes of kotlinc 2.4.21.
  // A range by its ends, an empty one like another; a list of ranges; a pair of one; a type above data classes as the key.
  [TestCase("data class R(val r: IntRange)\nfun f(a: Int): String = \"${setOf(R(1..a), R(1..2), R(1..3), R(5..1), R(IntRange.EMPTY)).size} ${R(1..a) in setOf(R(1..2))}\"", 2, "3 true")]
  [TestCase("data class R(val r: LongRange?)\nfun f(a: Int): String = \"${setOf(R(1L..2L), R(1L..2L), R(null), R(null)).size + a}\"", 0, "2")]
  [TestCase("data class R(val r: List<IntRange>)\nfun f(a: Int): String = \"${setOf(R(listOf(1..a)), R(listOf(1..2)), R(listOf(1..3))).size}\"", 2, "2")]
  [TestCase("fun f(a: Int): String = \"${mutableMapOf(Pair(1..2, \"x\") to 3)[Pair(1..a, \"x\")]}\"", 2, "3")]
  [TestCase("fun f(a: Int): String = \"${mutableMapOf(Pair(1..2, \"x\") to 3)[Pair(1..a, \"x\")]}\"", 3, "null")]
  [TestCase("fun f(a: Int): String = \"${setOf(Pair(mapOf(a to \"x\"), 1), Pair(mapOf(1 to \"x\"), 1)).size}\"", 1, "1")]
  [TestCase("fun f(a: Int): String = \"${setOf(Pair(mapOf(a to \"x\"), 1), Pair(mapOf(1 to \"x\"), 1)).size}\"", 2, "2")]
  [TestCase("data class N(val a: Int?, val s: String?)\nfun f(a: Int): String = \"${setOf(N(null, null), N(null, null), N(a, null), N(null, \"\"), N(0, null)).size}\"", 0, "3")]
  [TestCase("data class M(var a: Int)\nfun f(a: Int): String {\n  val k = M(1)\n  val m = mutableMapOf(k to 1)\n  k.a = a\n  return \"${m[k]} ${m[M(1)]} ${m[M(a)]} ${m.size}\"\n}", 2, "null null null 1")]
  [TestCase(Shapes + "fun f(a: Int): String {\n  val s = setOf<Sh>(Ci(1), Ci(a), Sq(1), No, No)\n  return \"${s.size} ${Ci(a) in s} ${Sq(2) in s} ${No in s}\"\n}", 1, "3 true false true")]
  [TestCase(Shapes + "fun f(a: Int): String {\n  val m = mutableMapOf<Sh, Int>()\n  m[Ci(1)] = 1\n  m[Ci(a)] = 2\n  m[Sq(1)] = 3\n  return \"${m.size} ${m[Ci(1)]} ${m[Sq(1)]} ${m[Sq(4)]}\"\n}", 1, "2 2 3 null")]
  [TestCase(Shapes + "fun f(a: Int): String = \"${setOf<Ba>(De(1), De(a), Ba(1)).size} ${listOf<Ba>(De(1), De(a)).distinct().size}\"", 1, "2 1")]
  public void TheKeysOfOtherTypes_AreKotlins(string source, int a, string expected) {
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a])), Is.EqualTo(expected));
      var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
      Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [a]), Is.EqualTo(expected), text);
    });
  }

  // distinct() of data classes compares by a loop of the module, which every backend writes.
  [TestCase("data class P(val a: Int)\nfun f(a: Int): Int = listOf(P(a), P(1), P(2)).distinct().size")]
  [TestCase("fun f(a: Int): Int = listOf(a to 1, 1 to 1, 2 to 1).distinct().size")]
  public void TheJavaScriptBackend_WritesDistinctOfValues(string source) {
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [1])), Is.EqualTo("2"));
      Assert.That(JavaScriptEmitter.Check(module, JavaScriptProfile.Default), Is.Empty);
    });
  }

  // A key of a type above a data class is one by value too: identity would find no equal one.
  [TestCase("setOf<Sh>(Ci(a), Ci(1)).size")]
  [TestCase("setOf<Ba>(De(a), De(1)).size")]
  [TestCase("listOf<Sh>(Ci(a), Ci(1)).distinct().size")]
  public void TheJavaScriptBackend_RefusesKeysOfATypeAboveADataClass(string value)
    => Assert.That(JavaScriptEmitter.Check(Import(Shapes + "fun f(a: Int): Int = " + value), JavaScriptProfile.Default).Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("a map or a set keyed by value"));

  // What a data class's equality compares by identity where Kotlin does not makes no key: a File in a list, an object of a type
  // above a data class, a MatchGroup; also where only a declaration names the collection, before the class has its fields.
  [TestCase("import java.io.File\ndata class G(val g: List<File>)\nfun f(a: Int): Int = setOf(G(listOf(File(\"a\"))), G(listOf(File(\"a\")))).size")]
  [TestCase("import java.io.File\nfun f(s: Set<G>): Int = s.size\ndata class G(val g: File)")]
  [TestCase("import java.io.File\nclass A(val m: Map<G, Int>)\ndata class G(val g: File)")]
  [TestCase(Shapes + "data class H(val s: Sh)\nfun f(a: Int): Int = setOf(H(Ci(a)), H(Ci(1))).size")]
  [TestCase(Shapes + "data class H(val s: Ba?)\nfun f(s: Set<H>): Int = s.size")]
  [TestCase("data class G(val g: MatchGroup)\nfun f(s: Set<G>): Int = s.size")]
  [TestCase("fun f(s: Set<MatchGroup>): Int = s.size")]
  public void AKeyComparedOtherwise_IsRefusedByName(string source)
    => Assert.That(Messages(source), Does.Contain("which Kotlin compares by equals and hashCode"));

  // The hash of a data class is no identity, so a HashSet of a type above one has the JVM's order, not one of insertion.
  [Test]
  public void AHashSetOfATypeAboveADataClass_WhoseOrderIsRead_IsRefused()
    => Assert.That(Messages(Shapes + "fun f(a: Int): String = hashSetOf<Ba>(De(a), De(1)).joinToString(\",\") { \"${it.t}\" }"), Does.Contain("enumerates in the order of their hashCode"));

  // A declaration that stands before the class of its key names it all the same.
  [Test]
  public void ADeclarationBeforeTheClassOfItsKey_IsAccepted()
    => Assert.That(Messages("fun f(s: Set<P>, p: P): Boolean = p in s\nclass A(val m: Map<P, Int>)\ndata class P(val a: Int, val b: List<Int>)"), Is.Empty);

}
