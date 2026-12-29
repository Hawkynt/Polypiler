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
/// outcomes are those of <c>kotlinc</c> 2.4.21 on Temurin 27. A <c>Double</c> or <c>Float</c> property hashes as
/// <c>doubleToLongBits</c> and <c>floatToIntBits</c> do, a <c>Char</c> as its code, a <c>null</c> as 0.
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

  private const string Floats = "data class D(val x: Double)\ndata class F(val x: Float, val c: Char)\ndata class O(val n: Int?, val s: String?)\ndata class Q(val d: D?, val b: Byte, val l: Long?)\n\nfun f(): String {\n    val out = mutableListOf<String>()\n    val dd = HashSet<D>()\n    for (x in doubleArrayOf(0.0, -0.0, 0.0 / 0.0, Double.NaN, 2.5, 1.0, -1e300, Double.NEGATIVE_INFINITY, 1.0 / 3.0)) dd.add(D(x))\n    out.add(\"${dd.size} \" + dd.joinToString(\",\") { \"${it.x}\" } + \" ${D(0.0) == D(-0.0)} ${D(Double.NaN) == D(0.0 / 0.0)}\")\n    val ff = HashMap<F, Int>()\n    for (i in 0 until 14) ff[F(i * 0.25f - 1f, 'a' + i % 3)] = i\n    ff[F(-0f, 'b')] = 40\n    ff[F(Float.NaN, 'z')] = 41\n    ff[F(Float.NaN, 'z')] = 42\n    out.add(\"${ff.size} \" + ff.keys.joinToString(\",\") { \"${it.x}${it.c}=${ff[it]}\" })\n    val oo = HashSet<O>()\n    for (o in listOf(O(1, null), O(null, \"x\"), O(null, null), O(1, null), O(2, \"y\"), O(null, null), O(-7, \"x\"), O(0, \"\"))) oo.add(o)\n    out.add(\"${oo.size} \" + oo.joinToString(\",\") { \"${it.n}/${it.s}\" })\n    val none: Int? = null\n    val pn = HashSet<Pair<Int?, Double>>()\n    for (p in listOf(none to 0.0, none to -0.0, 1 to 0.0, none to 0.0, 3 to Double.NaN, 3 to Double.NaN, -1 to 1e-9)) pn.add(p)\n    out.add(\"${pn.size} \" + pn.joinToString(\",\") { \"${it.first}:${it.second}\" })\n    val qs = HashMap<Q, String>()\n    for (i in 0 until 10) qs[Q(if (i % 3 == 0) null else D(i * 1.5), (i * 37).toByte(), if (i % 2 == 0) null else i * 3000000000L)] = \"q$i\"\n    out.add(qs.keys.joinToString(\",\") { \"${qs[it]}\" })\n    val tr = HashSet<Triple<Int, Float?, String?>>()\n    for (i in 0 until 12) tr.add(Triple(i % 5 - 2, if (i % 4 == 0) null else i / 8f, if (i % 3 == 0) null else \"t${i % 2}\"))\n    out.add(\"${tr.size} \" + tr.joinToString(\",\") { \"${it.first}${it.second}${it.third}\" })\n    return out.joinToString(\"|\")\n}\n";

  private const string FloatsExpected = "8 0.0,-0.0,1.0,-Infinity,0.3333333333333333,2.5,-1.0E300,NaN false true|16 -1.0a=0,-0.25a=3,0.5a=6,1.25a=9,2.0a=12,-0.75b=1,0.0b=4,0.75b=7,1.5b=10,-0.0b=40,-0.5c=2,0.25c=5,1.0c=8,1.75c=11,2.25b=13,NaNz=42|6 null/null,-7/x,0/,2/y,null/x,1/null|5 null:0.0,null:-0.0,3:NaN,-1:1.0E-9,1:0.0|q0,q8,q3,q1,q5,q7,q9,q4,q6,q2|12 -10.75null,-2nullnull,10.375null,21.125null,-21.25t0,-20.625t1,-10.125t1,00.25t0,-11.375t1,00.875t1,1nullt0,2nullt0";

  // The same keys in the order of insertion, where only their equality shows: -0.0 is not 0.0, NaN is NaN.
  private const string Inserted = "data class D(val x: Double)\ndata class F(val x: Float, val c: Char)\ndata class O(val n: Int?, val s: String?)\ndata class Q(val d: D?, val b: Byte, val l: Long?)\n\nfun f(): String {\n    val out = mutableListOf<String>()\n    val dd = LinkedHashSet<D>()\n    for (x in doubleArrayOf(0.0, -0.0, 0.0 / 0.0, Double.NaN, 2.5, 1.0, -1e300, Double.NEGATIVE_INFINITY, 1.0 / 3.0)) dd.add(D(x))\n    out.add(\"${dd.size} \" + dd.joinToString(\",\") { \"${it.x}\" } + \" ${D(0.0) == D(-0.0)} ${D(Double.NaN) == D(0.0 / 0.0)}\")\n    val ff = LinkedHashMap<F, Int>()\n    for (i in 0 until 14) ff[F(i * 0.25f - 1f, 'a' + i % 3)] = i\n    ff[F(-0f, 'b')] = 40\n    ff[F(Float.NaN, 'z')] = 41\n    ff[F(Float.NaN, 'z')] = 42\n    out.add(\"${ff.size} \" + ff.keys.joinToString(\",\") { \"${it.x}${it.c}=${ff[it]}\" })\n    val oo = LinkedHashSet<O>()\n    for (o in listOf(O(1, null), O(null, \"x\"), O(null, null), O(1, null), O(2, \"y\"), O(null, null), O(-7, \"x\"), O(0, \"\"))) oo.add(o)\n    out.add(\"${oo.size} \" + oo.joinToString(\",\") { \"${it.n}/${it.s}\" })\n    val none: Int? = null\n    val pn = LinkedHashSet<Pair<Int?, Double>>()\n    for (p in listOf(none to 0.0, none to -0.0, 1 to 0.0, none to 0.0, 3 to Double.NaN, 3 to Double.NaN, -1 to 1e-9)) pn.add(p)\n    out.add(\"${pn.size} \" + pn.joinToString(\",\") { \"${it.first}:${it.second}\" })\n    val qs = LinkedHashMap<Q, String>()\n    for (i in 0 until 10) qs[Q(if (i % 3 == 0) null else D(i * 1.5), (i * 37).toByte(), if (i % 2 == 0) null else i * 3000000000L)] = \"q$i\"\n    out.add(qs.keys.joinToString(\",\") { \"${qs[it]}\" })\n    val tr = LinkedHashSet<Triple<Int, Float?, String?>>()\n    for (i in 0 until 12) tr.add(Triple(i % 5 - 2, if (i % 4 == 0) null else i / 8f, if (i % 3 == 0) null else \"t${i % 2}\"))\n    out.add(\"${tr.size} \" + tr.joinToString(\",\") { \"${it.first}${it.second}${it.third}\" })\n    return out.joinToString(\"|\")\n}\n";

  private const string InsertedExpected = "8 0.0,-0.0,NaN,2.5,1.0,-1.0E300,-Infinity,0.3333333333333333 false true|16 -1.0a=0,-0.75b=1,-0.5c=2,-0.25a=3,0.0b=4,0.25c=5,0.5a=6,0.75b=7,1.0c=8,1.25a=9,1.5b=10,1.75c=11,2.0a=12,2.25b=13,-0.0b=40,NaNz=42|6 1/null,null/x,null/null,2/y,-7/x,0/|5 null:0.0,null:-0.0,1:0.0,3:NaN,-1:1.0E-9|q0,q1,q2,q3,q4,q5,q6,q7,q8,q9|12 -2nullnull,-10.125t1,00.25t0,10.375null,2nullt0,-20.625t1,-10.75null,00.875t1,1nullt0,21.125null,-21.25t0,-11.375t1";

  // Double properties with -0.0, NaN and infinities; Float and Char properties over a doubling, -0.0f and NaN; nullable Int
  // and String properties, null among them; a pair of a nullable Int and a Double; a nullable data class, a Byte and a
  // nullable Long; triples with a nullable Float and a nullable String (#2817).
  [Test]
  public void FloatCharAndNullableProperties_EnumerateInTheJvmsOrder()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Floats), new PrototypeCall("f", [])), Is.EqualTo(FloatsExpected));

  [TestCase("Default")]
  [TestCase("Net20")]
  public void InCSharp_FloatCharAndNullablePropertiesEnumerateInTheJvmsOrder(string profile) {
    var text = LegalizedCSharp.Emit(Import(Floats), profile == "Net20" ? CSharpProfile.Net20 : CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(FloatsExpected));
  }

  [Test]
  public void FloatAndNullableProperties_CompareAsKotlinInTheOrderOfInsertion()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Inserted), new PrototypeCall("f", [])), Is.EqualTo(InsertedExpected));

  [Test]
  public void InCSharp_FloatAndNullablePropertiesCompareAsKotlinInTheOrderOfInsertion() {
    var text = LegalizedCSharp.Emit(Import(Inserted), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(InsertedExpected));
  }

  // A property without a Java hash the IR has: a list, a set.
  [TestCase("data class L(val xs: List<Int>)\nfun f(a: Int): String = hashSetOf(L(listOf(a))).joinToString(\",\") { \"${it.xs}\" }")]
  [TestCase("data class S(val n: Int, val xs: Set<String>)\nfun f(a: Int): String = hashSetOf(S(a, setOf(\"x\"))).joinToString(\",\") { \"${it.n}\" }")]
  public void AKeyWithoutAJavaHash_IsRefused(string source)
    => Assert.That(Messages(source), Does.Contain("enumerates in the order of their hashCode"));
}
