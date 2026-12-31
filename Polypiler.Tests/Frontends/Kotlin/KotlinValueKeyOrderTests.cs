using System;
using System.Collections.Generic;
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

  // A declaration that names the map or the set before the data class has its properties: a parameter, a property, a result,
  // through two functions, a key that holds the class, a type read from the initializer; data classes as the values of a map.
  private static IEnumerable<TestCaseData> Declared() {
    yield return new TestCaseData("fun show(m: HashMap<P, Int>): String = m.entries.joinToString(\",\") { \"${it.key.a}/${it.key.b}=${it.value}\" }\ndata class P(val a: Int, val b: Int)\nfun g(): String {\n    val m = HashMap<P, Int>()\n    for (i in 0 until 14) m[P(i % 6, -i)] = i\n    return show(m)\n}", "0/0=0,0/-6=6,0/-12=12,5/-11=11,4/-10=10,1/-13=13,3/-9=9,5/-5=5,2/-8=8,4/-4=4,1/-7=7,3/-3=3,2/-2=2,1/-1=1").SetArgDisplayNames("ParameterHashMap");
    yield return new TestCaseData("fun show(m: Map<P, Int>): String = m.entries.joinToString(\",\") { \"${it.key.a}/${it.key.b}=${it.value}\" }\ndata class P(val a: Int, val b: Int)\nfun g(): String {\n    val m = HashMap<P, Int>()\n    for (i in 0 until 14) m[P(i % 6, -i)] = i\n    return show(m)\n}", "0/0=0,0/-6=6,0/-12=12,5/-11=11,4/-10=10,1/-13=13,3/-9=9,5/-5=5,2/-8=8,4/-4=4,1/-7=7,3/-3=3,2/-2=2,1/-1=1").SetArgDisplayNames("ParameterMap");
    yield return new TestCaseData("class H(val s: Set<P>)\ndata class P(val a: Int, val b: Int)\nfun g(): String {\n    val s = HashSet<P>()\n    for (i in 0 until 14) s.add(P(i * 7 % 11, i % 5 - 2))\n    return H(s).s.joinToString(\",\") { \"${it.a}/${it.b}\" }\n}", "1/1,0/-1,0/-2,9/-1,10/1,7/-1,7/0,8/2,4/-2,5/0,6/2,2/-2,3/0,3/1").SetArgDisplayNames("ConstructorSet");
    yield return new TestCaseData("class H { val m: MutableMap<P, Int> = HashMap() }\ndata class P(val a: Int, val b: Int)\nfun g(): String {\n    val h = H()\n    for (i in 0 until 14) h.m[P(i * 5, i)] = i\n    return h.m.values.joinToString(\",\")\n}", "0,8,7,6,5,13,4,12,3,11,2,10,1,9").SetArgDisplayNames("PropertyMap");
    yield return new TestCaseData("fun made(): Set<P> {\n    val s = HashSet<P>()\n    for (i in 0 until 14) s.add(P(-i, i))\n    return s\n}\ndata class P(val a: Int, val b: Int)\nfun g(): String = made().joinToString(\",\") { \"${it.b}\" }", "0,13,12,11,10,9,8,7,6,5,4,3,2,1").SetArgDisplayNames("ResultSet");
    yield return new TestCaseData("fun a(s: Set<P>): String = b(s)\nfun b(t: Set<P>): String = t.joinToString(\",\") { \"${it.a}\" }\ndata class P(val a: Int, val b: Int)\nfun g(): String = a(hashSetOf(P(33, 1), P(2, 2), P(17, 9)))", "33,2,17").SetArgDisplayNames("Chain");
    yield return new TestCaseData("class H(val m: HashMap<Pair<P, String>, Int>)\ndata class P(val a: Int, val b: Int)\nfun g(): String {\n    val m = HashMap<Pair<P, String>, Int>()\n    for (i in 0 until 14) m[P(i, 3) to \"s$i\"] = i\n    return H(m).m.values.joinToString(\",\")\n}", "3,4,5,6,7,8,9,10,0,11,1,12,2,13").SetArgDisplayNames("Tuples");
    yield return new TestCaseData("val all = hashSetOf(P(33, 1), P(2, 2), P(17, 3), P(2, 2))\ndata class P(val a: Int, val b: Int)\nfun g(): String = all.joinToString(\",\") { \"${it.a}\" }", "33,2,17").SetArgDisplayNames("Inferred");
    yield return new TestCaseData("fun show(m: Map<String, P>): String = m.entries.joinToString(\",\") { \"${it.key}=${it.value.a}\" }\ndata class P(val a: Int, val b: Int)\nfun g(): String = show(hashMapOf(\"pear\" to P(1, 1), \"apple\" to P(2, 2), \"fig\" to P(3, 3), \"k9\" to P(4, 4)))", "apple=2,pear=1,fig=3,k9=4").SetArgDisplayNames("Values");
  }

  [TestCaseSource(nameof(Declared))]
  public void ADeclaredMapOrSet_KeepsTheJvmsOrder(string source, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("g", [])), Is.EqualTo(expected));

  [TestCaseSource(nameof(Declared))]
  public void InCSharp_ADeclaredMapOrSetKeepsTheJvmsOrder(string source, string expected) {
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("g").Invoke(null, []), Is.EqualTo(expected));
  }

  // Refused where the declaration names it, once the class has its properties.
  [TestCase("fun show(s: HashSet<D>): Int = s.size\ndata class D(val x: Double)\nfun f(a: Int): Int = a")]
  [TestCase("class H(val m: HashMap<Pair<D, Int>, Int>)\ndata class D(val x: List<Int>)\nfun f(a: Int): Int = a")]
  [TestCase("fun show(s: HashSet<Q>): Int = s.size\ndata class Q(val x: Int) { override fun hashCode(): Int = -x }\nfun f(a: Int): Int = a")]
  public void ADeclaredKeyWithoutAJavaHash_IsRefused(string source)
    => Assert.That(Messages(source), Does.Contain("enumerates in the order of their hashCode"));

  // One declared type has one order: a set of the order of insertion is not copied into the JVM's.
  [TestCase("data class P(val a: Int)\nfun show(s: Set<P>): String = s.joinToString(\",\") { \"${it.a}\" }\nfun f(): String = show(hashSetOf(P(33), P(2))) + show(setOf(P(33), P(2)))")]
  [TestCase("data class P(val a: Int)\nfun show(m: Map<String, P>): String = m.keys.joinToString(\",\")\nfun f(): String = show(hashMapOf(\"b\" to P(33), \"a\" to P(2))) + show(mapOf(\"b\" to P(33), \"a\" to P(2)))")]
  public void ASetOrMapOfBothOrders_IsRefused(string source)
    => Assert.That(Messages(source), Does.Contain("in the order of insertion where a"));

  // A property without a Java hash the IR has: a Double, a list, a nullable one.
  [TestCase("data class D(val x: Double)\nfun f(a: Int): String = hashSetOf(D(1.0), D(a.toDouble())).joinToString(\",\") { \"${it.x}\" }")]
  [TestCase("data class L(val xs: List<Int>)\nfun f(a: Int): String = hashSetOf(L(listOf(a))).joinToString(\",\") { \"${it.xs}\" }")]
  [TestCase("data class O(val n: Int?)\nfun f(a: Int): String = hashSetOf(O(a), O(null)).joinToString(\",\") { \"${it.n}\" }")]
  public void AKeyWithoutAJavaHash_IsRefused(string source)
    => Assert.That(Messages(source), Does.Contain("enumerates in the order of their hashCode"));
}
