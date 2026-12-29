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
/// A <c>HashMap</c> or <c>HashSet</c> keyed by data classes, pairs and triples in the JVM's order (#2817): the Java hash of
/// such a key is <c>31 * h + hash(property)</c> over its properties, as their generated <c>hashCode</c> computes it. The
/// outcomes are those of <c>kotlinc</c> 2.4.21 on Temurin 27.
/// </summary>
[TestFixture]
public sealed class KotlinValueKeyOrderTests {

  private const string Ordered = "data class P(val a: Int, val b: Int)\ndata class N(val name: String, val p: P)\ndata class W(val big: Long, val on: Boolean, val s: Short)\n\nfun f(): String {\n    val out = mutableListOf<String>()\n    val pairs = hashSetOf(1 to 2, 2 to 1, 1 to 2, 0 to 0, 10 to -3, -1 to 7)\n    out.add(\"${pairs.size} ${pairs.joinToString(\",\") { \"${it.first}:${it.second}\" }}\")\n    val hm = HashMap<Pair<Int, Int>, Int>()\n    for (i in 0 until 12) hm[(i * 7 % 5) to (i % 4)] = i\n    out.add(hm.keys.joinToString(\",\") { \"${it.first}${it.second}=${hm[it]}\" })\n    val nested = hashMapOf(N(\"x\", P(1, 1)) to 1, N(\"y\", P(0, 2)) to 2, N(\"x\", P(1, 1)) to 3, N(\"abc\", P(-5, 9)) to 4)\n    out.add(\"${nested.size} ${nested[N(\"x\", P(1, 1))]} ${nested.keys.joinToString(\",\") { it.name }}\")\n    val hs = HashSet<P>()\n    for (i in 0 until 20) hs.add(P(i % 6, i % 4))\n    out.add(hs.joinToString(\",\") { \"${it.a}${it.b}\" })\n    val ws = hashSetOf(W(5000000000L, true, 3), W(-1L, false, -2), W(1L shl 40, true, 0), W(7L, false, 7))\n    out.add(ws.joinToString(\",\") { \"${it.big}\" })\n    val tri = hashSetOf(Triple(1, \"a\", true), Triple(2, \"b\", false), Triple(1, \"a\", true), Triple(0, \"zz\", true))\n    out.add(tri.joinToString(\",\") { it.second })\n    val many = HashSet<Pair<String, Int>>()\n    for (i in 0 until 30) many.add(\"k${i % 13}\" to i % 3)\n    out.add(\"${many.size} \" + many.joinToString(\",\") { \"${it.first}/${it.second}\" })\n    return out.joinToString(\"|\")\n}\n";

  private const string Expected = "5 0:0,1:2,10:-3,-1:7,2:1|00=0,22=6,01=5,23=11,13=3,02=10,30=4,42=2,31=9,21=1,43=7,10=8|3 3 x,y,abc|00,11,22,33,02,13,40,51,20,31,42,53|-1,7,1099511627776,5000000000|b,zz,a|30 k12/1,k12/0,k10/1,k10/2,k9/1,k9/0,k7/1,k5/0,k7/2,k3/1,k3/0,k5/2,k1/1,k1/0,k3/2,k1/2,k11/0,k11/2,k8/0,k6/0,k8/2,k6/1,k2/0,k4/2,k4/1,k0/0,k2/2,k2/1,k0/2,k0/1";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Messages(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.Message));

  // Pairs, a HashMap of pairs that doubles, a data class holding a data class and a string, a HashSet that doubles,
  // Long, Boolean and Short properties, triples, pairs of strings over three doublings.
  [Test]
  public void ValueKeys_EnumerateInTheJvmsOrder()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Ordered), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  [Test]
  public void InCSharp_ValueKeysEnumerateInTheJvmsOrder() {
    var text = LegalizedCSharp.Emit(Import(Ordered), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }

  // A property without a Java hash the IR has: a Double, a list, a nullable one.
  [TestCase("data class D(val x: Double)\nfun f(a: Int): String = hashSetOf(D(1.0), D(a.toDouble())).joinToString(\",\") { \"${it.x}\" }")]
  [TestCase("data class L(val xs: List<Int>)\nfun f(a: Int): String = hashSetOf(L(listOf(a))).joinToString(\",\") { \"${it.xs}\" }")]
  [TestCase("data class O(val n: Int?)\nfun f(a: Int): String = hashSetOf(O(a), O(null)).joinToString(\",\") { \"${it.n}\" }")]
  public void AKeyWithoutAJavaHash_IsRefused(string source)
    => Assert.That(Messages(source), Does.Contain("enumerates in the order of their hashCode"));
}
