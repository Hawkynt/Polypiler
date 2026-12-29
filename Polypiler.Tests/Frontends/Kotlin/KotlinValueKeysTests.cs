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
}
