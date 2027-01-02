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
/// Objects compared as Kotlin's <c>equals</c> compares them wherever they stand - in <c>==</c>, a data class, a collection or a key: one of
/// a sealed, an open or an interface type by its class at run time (#4584), a <c>File</c>, a <c>ByteOrder</c> and a <c>Charset</c> by what
/// they name (#4593, #4419). The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinHeldEqualityTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  /// <summary>The snippets, each a function <c>f</c> of one Int, with what kotlinc's program gives for each argument.</summary>
  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("two classes, equal properties", "sealed interface Sh1\ndata class Ci1(val r: Int) : Sh1\ndata class Sq1(val s: Int) : Sh1\nclass Pl1(val p: Int) : Sh1\ndata object No1 : Sh1\nobject Ob1 : Sh1\nfun mk1(i: Int): Sh1 = if (i < 10) Ci1(i) else if (i < 20) Sq1(i - 10) else if (i < 30) Pl1(i) else if (i < 40) No1 else Ob1\nfun f(a: Int): String = \"${mk1(a) == mk1(a + 10)} ${mk1(a + 10) == mk1(a)}\"", [(1, "false false")]),
    ("a property of a data class", "sealed interface Sh2\ndata class Ci2(val r: Int) : Sh2\ndata class Sq2(val s: Int) : Sh2\nclass Pl2(val p: Int) : Sh2\ndata object No2 : Sh2\nobject Ob2 : Sh2\nfun mk2(i: Int): Sh2 = if (i < 10) Ci2(i) else if (i < 20) Sq2(i - 10) else if (i < 30) Pl2(i) else if (i < 40) No2 else Ob2\ndata class H2(val s: Sh2)\nfun f(a: Int): String = \"${H2(mk2(a)) == H2(mk2(1))} ${H2(mk2(a)) == H2(mk2(a))}\"", [(1, "true true"), (11, "false true"), (21, "false false"), (31, "false true"), (41, "false true")]),
    ("a nullable property", "sealed interface Sh3\ndata class Ci3(val r: Int) : Sh3\ndata class Sq3(val s: Int) : Sh3\nclass Pl3(val p: Int) : Sh3\ndata object No3 : Sh3\nobject Ob3 : Sh3\nfun mk3(i: Int): Sh3 = if (i < 10) Ci3(i) else if (i < 20) Sq3(i - 10) else if (i < 30) Pl3(i) else if (i < 40) No3 else Ob3\ndata class H3(val s: Sh3?)\nfun f(a: Int): String { val n = if (a > 5) null else mk3(a); return \"${H3(n) == H3(mk3(1))} ${H3(n) == H3(n)} ${H3(null) == H3(n)}\" }", [(1, "true true false"), (2, "false true false"), (7, "false true true")]),
    ("search of a list", "sealed interface Sh4\ndata class Ci4(val r: Int) : Sh4\ndata class Sq4(val s: Int) : Sh4\nclass Pl4(val p: Int) : Sh4\ndata object No4 : Sh4\nobject Ob4 : Sh4\nfun mk4(i: Int): Sh4 = if (i < 10) Ci4(i) else if (i < 20) Sq4(i - 10) else if (i < 30) Pl4(i) else if (i < 40) No4 else Ob4\nfun f(a: Int): String { val xs = listOf(mk4(11), mk4(1), mk4(31), mk4(21)); return \"${xs.indexOf(mk4(a))} ${xs.contains(mk4(a))} ${mk4(a) in xs} ${mk4(a) !in xs}\" }", [(1, "1 true true false"), (2, "-1 false false true"), (11, "0 true true false"), (21, "-1 false false true"), (31, "2 true true false")]),
    ("== of lists", "sealed interface Sh5\ndata class Ci5(val r: Int) : Sh5\ndata class Sq5(val s: Int) : Sh5\nclass Pl5(val p: Int) : Sh5\ndata object No5 : Sh5\nobject Ob5 : Sh5\nfun mk5(i: Int): Sh5 = if (i < 10) Ci5(i) else if (i < 20) Sq5(i - 10) else if (i < 30) Pl5(i) else if (i < 40) No5 else Ob5\nfun f(a: Int): String = \"${listOf(mk5(1), mk5(11)) == listOf(mk5(a), mk5(11))} ${listOf(mk5(1)) != listOf(mk5(a))}\"", [(1, "true false"), (2, "false true")]),
    ("distinct", "sealed interface Sh6\ndata class Ci6(val r: Int) : Sh6\ndata class Sq6(val s: Int) : Sh6\nclass Pl6(val p: Int) : Sh6\ndata object No6 : Sh6\nobject Ob6 : Sh6\nfun mk6(i: Int): Sh6 = if (i < 10) Ci6(i) else if (i < 20) Sq6(i - 10) else if (i < 30) Pl6(i) else if (i < 40) No6 else Ob6\nfun f(a: Int): String = \"${listOf(mk6(1), mk6(a), mk6(11), mk6(31), mk6(31), mk6(21), mk6(21)).distinct().size}\"", [(1, "5"), (2, "6")]),
    ("null on one side and on both", "sealed interface Sh7\ndata class Ci7(val r: Int) : Sh7\ndata class Sq7(val s: Int) : Sh7\nclass Pl7(val p: Int) : Sh7\ndata object No7 : Sh7\nobject Ob7 : Sh7\nfun mk7(i: Int): Sh7 = if (i < 10) Ci7(i) else if (i < 20) Sq7(i - 10) else if (i < 30) Pl7(i) else if (i < 40) No7 else Ob7\nfun f(a: Int): String { val x: Sh7? = if (a == 1) null else mk7(a); val y: Sh7? = null; val z: Sh7? = mk7(2); return \"${x == y} ${x == z} ${z == x} ${x == mk7(2)} ${mk7(2) == x} ${x != null}\" }", [(1, "true false false false false false"), (2, "false true true true true true"), (3, "false false false false false true")]),
    ("a value of the class below", "sealed interface Sh9\ndata class Ci9(val r: Int) : Sh9\ndata class Sq9(val s: Int) : Sh9\nclass Pl9(val p: Int) : Sh9\ndata object No9 : Sh9\nobject Ob9 : Sh9\nfun mk9(i: Int): Sh9 = if (i < 10) Ci9(i) else if (i < 20) Sq9(i - 10) else if (i < 30) Pl9(i) else if (i < 40) No9 else Ob9\nfun f(a: Int): String { val s = mk9(a); return \"${s == Ci9(1)} ${Ci9(1) == s} ${s != Ci9(1)} ${s === Ci9(1)}\" }", [(1, "true true false false"), (2, "false false true false"), (11, "false false true false"), (21, "false false true false")]),
    ("a when over values", "sealed interface Sh10\ndata class Ci10(val r: Int) : Sh10\ndata class Sq10(val s: Int) : Sh10\nclass Pl10(val p: Int) : Sh10\ndata object No10 : Sh10\nobject Ob10 : Sh10\nfun mk10(i: Int): Sh10 = if (i < 10) Ci10(i) else if (i < 20) Sq10(i - 10) else if (i < 30) Pl10(i) else if (i < 40) No10 else Ob10\nfun f(a: Int): String = when (mk10(a)) { Ci10(1) -> \"one\"; Sq10(1) -> \"square\"; No10 -> \"no\"; Ob10 -> \"ob\"; else -> \"else\" }", [(1, "one"), (2, "else"), (11, "square"), (31, "no"), (41, "ob")]),
    ("an interface between", "interface Top11\nsealed interface Mid11 : Top11\ndata class L11(val n: Int) : Mid11\nclass K11 : Top11\nfun m11(i: Int): Top11 = if (i < 10) L11(i) else K11()\nfun f(a: Int): String { val x: Mid11 = L11(a); return \"${m11(a) == m11(a)} ${m11(a) == x} ${x == m11(1)}\" }", [(1, "true true true"), (2, "true true false"), (11, "false false false")]),
    ("identity stays", "sealed interface Sh13\ndata class Ci13(val r: Int) : Sh13\ndata class Sq13(val s: Int) : Sh13\nclass Pl13(val p: Int) : Sh13\ndata object No13 : Sh13\nobject Ob13 : Sh13\nfun mk13(i: Int): Sh13 = if (i < 10) Ci13(i) else if (i < 20) Sq13(i - 10) else if (i < 30) Pl13(i) else if (i < 40) No13 else Ob13\nfun f(a: Int): String { val x = mk13(a); val y = x; return \"${x === y} ${x === mk13(a)} ${x !== mk13(a)}\" }", [(1, "true false true"), (31, "true true false")]),
    ("a pair of them", "sealed interface Sh14\ndata class Ci14(val r: Int) : Sh14\ndata class Sq14(val s: Int) : Sh14\nclass Pl14(val p: Int) : Sh14\ndata object No14 : Sh14\nobject Ob14 : Sh14\nfun mk14(i: Int): Sh14 = if (i < 10) Ci14(i) else if (i < 20) Sq14(i - 10) else if (i < 30) Pl14(i) else if (i < 40) No14 else Ob14\nfun f(a: Int): String = \"${Pair(mk14(a), 1) == Pair(mk14(1), 1)} ${listOf(mk14(a) to 2).contains(mk14(1) to 2)}\"", [(1, "true true"), (2, "false false")]),
    ("remove of a list", "sealed interface Sh16\ndata class Ci16(val r: Int) : Sh16\ndata class Sq16(val s: Int) : Sh16\nclass Pl16(val p: Int) : Sh16\ndata object No16 : Sh16\nobject Ob16 : Sh16\nfun mk16(i: Int): Sh16 = if (i < 10) Ci16(i) else if (i < 20) Sq16(i - 10) else if (i < 30) Pl16(i) else if (i < 40) No16 else Ob16\nfun f(a: Int): String { val xs = mutableListOf(mk16(1), mk16(2), mk16(1)); val r = xs.remove(mk16(a)); return \"$r ${xs.size}\" }", [(1, "true 2"), (3, "false 3")]),
    ("evaluated once, left first", "sealed interface Sh21\ndata class Ci21(val r: Int) : Sh21\ndata class Sq21(val s: Int) : Sh21\nclass Pl21(val p: Int) : Sh21\ndata object No21 : Sh21\nobject Ob21 : Sh21\nfun mk21(i: Int): Sh21 = if (i < 10) Ci21(i) else if (i < 20) Sq21(i - 10) else if (i < 30) Pl21(i) else if (i < 40) No21 else Ob21\nvar log21 = \"\"\nfun n21(i: Int): Sh21 { log21 += i; return mk21(i) }\nfun f(a: Int): String { log21 = \"\"; val r = n21(a) == n21(1); val q = n21(3) == Ci21(a); return \"$r $q $log21\" }", [(1, "true false 113"), (2, "false false 213")]),
    ("File in a data class", "import java.io.File\ndata class P23(val o: File)\nfun f(a: Int): String = \"${P23(File(\"a$a\")) == P23(File(\"a1\"))} ${P23(File(\"a$a\")) != P23(File(\"a1\"))}\"", [(1, "true false"), (2, "false true")]),
    ("File in collections", "import java.io.File\nfun f(a: Int): String { val x = File(\"a$a\"); val xs = listOf(File(\"b\"), File(\"a1\")); return \"${xs.contains(x)} ${xs.indexOf(x)} ${listOf(x) == listOf(File(\"a1\"))} ${listOf(x, File(\"a1\")).distinct().size} ${(x to 1) == (File(\"a1\") to 1)} ${mapOf(1 to x) == mapOf(1 to File(\"a1\"))}\" }", [(1, "true 1 true 1 true true"), (2, "false -1 false 2 false false")]),
    ("File nullable", "import java.io.File\ndata class P25(val o: File?)\nfun f(a: Int): String { val x = if (a == 0) null else File(\"a$a\"); return \"${P25(x) == P25(File(\"a1\"))} ${P25(x) == P25(null)} ${x == File(\"a1\")}\" }", [(0, "false true false"), (1, "true false true"), (2, "false false false")]),
    ("File remove", "import java.io.File\nfun f(a: Int): String { val xs = mutableListOf(File(\"a1\"), File(\"a2\")); xs.remove(File(\"a$a\")); return \"${xs.size} ${xs[0].path}\" }", [(1, "1 a2"), (2, "1 a1"), (3, "2 a1")]),
    ("File identity", "import java.io.File\nfun f(a: Int): String { val x = File(\"a$a\"); val y = x; return \"${x === y} ${x === File(\"a$a\")}\" }", [(1, "true false")]),
    ("ByteOrder in a data class", "import java.nio.ByteBuffer\nimport java.nio.ByteOrder\ndata class Q29(val o: ByteOrder)\nfun o29(i: Int) = if (i == 1) ByteOrder.BIG_ENDIAN else ByteOrder.LITTLE_ENDIAN\nfun f(a: Int): String = \"${Q29(o29(a)) == Q29(ByteOrder.BIG_ENDIAN)} ${listOf(o29(a)).contains(ByteOrder.BIG_ENDIAN)} ${listOf(ByteOrder.BIG_ENDIAN).indexOf(o29(a))} ${listOf(o29(a), o29(1)).distinct().size}\"", [(1, "true true 0 1"), (2, "false false -1 2")]),
    ("=== of orders", "import java.nio.ByteBuffer\nimport java.nio.ByteOrder\nfun f(a: Int): String { val b = ByteBuffer.allocate(4); if (a == 2) b.order(ByteOrder.LITTLE_ENDIAN); return \"${ByteOrder.BIG_ENDIAN === b.order()} ${b.order() !== ByteOrder.BIG_ENDIAN} ${b.order() === ByteOrder.LITTLE_ENDIAN} ${b.order() == ByteOrder.BIG_ENDIAN}\" }", [(1, "true false false true"), (2, "false true true false")]),
    ("=== of a nullable order", "import java.nio.ByteBuffer\nimport java.nio.ByteOrder\nfun f(a: Int): String { val o: ByteOrder? = if (a == 1) ByteOrder.BIG_ENDIAN else null; return \"${o === ByteOrder.BIG_ENDIAN} ${o === null}\" }", [(1, "true false"), (2, "false true")]),
    ("Charset in a data class", "import java.nio.charset.Charset\ndata class C33(val c: Charset)\nfun c33(i: Int): Charset = if (i == 1) Charsets.UTF_8 else Charsets.ISO_8859_1\nfun f(a: Int): String = \"${C33(c33(a)) == C33(Charsets.UTF_8)} ${listOf(c33(a)).contains(Charsets.UTF_8)} ${listOf(Charsets.UTF_8, c33(a)).distinct().size} ${listOf(c33(a)) == listOf(Charsets.UTF_8)}\"", [(1, "true true 1 true"), (2, "false false 2 false")]),
    ("=== of charsets", "import java.nio.charset.Charset\nfun c34(i: Int): Charset = if (i == 1) Charsets.UTF_8 else Charsets.ISO_8859_1\nfun f(a: Int): String = \"${c34(a) === Charsets.UTF_8} ${c34(a) !== Charsets.UTF_8}\"", [(1, "true false"), (2, "false true")]),
    ("ByteBuffer in a list", "import java.nio.ByteBuffer\nimport java.nio.ByteOrder\nfun w36(a: Int): ByteBuffer = ByteBuffer.wrap(byteArrayOf(a.toByte()))\ndata class W36(val b: ByteBuffer)\nfun f(a: Int): String = \"${listOf(w36(1)).contains(w36(a))} ${W36(w36(1)) == W36(w36(a))} ${listOf(w36(1), w36(a)).distinct().size}\"", [(1, "true true 1"), (2, "false false 2")]),
    ("a local data class", "interface Lo41\nfun f(a: Int): String { data class In41(val n: Int) : Lo41\n  val x: Lo41 = In41(a); val y: Lo41 = In41(1); return \"${x == y} ${listOf(x).contains(y)}\" }", [(1, "true true"), (2, "false false")]),
    ("a nested data class", "sealed class Ou42 { data class A42(val n: Int) : Ou42()\n  data class B42(val s: String) : Ou42()\n  object C42 : Ou42() }\nfun m42(i: Int): Ou42 = if (i < 5) Ou42.A42(i) else if (i < 10) Ou42.B42(\"b$i\") else Ou42.C42\nfun f(a: Int): String = \"${m42(a) == m42(1)} ${m42(a) == m42(a)} ${m42(a) == Ou42.C42} ${m42(a) == Ou42.B42(\"b6\")}\"", [(1, "true true false false"), (2, "false true false false"), (6, "false true false true"), (11, "false true true false")]),
    ("a smart cast", "sealed interface Sh43\ndata class Ci43(val r: Int) : Sh43\ndata class Sq43(val s: Int) : Sh43\nclass Pl43(val p: Int) : Sh43\ndata object No43 : Sh43\nobject Ob43 : Sh43\nfun mk43(i: Int): Sh43 = if (i < 10) Ci43(i) else if (i < 20) Sq43(i - 10) else if (i < 30) Pl43(i) else if (i < 40) No43 else Ob43\nfun f(a: Int): String { val x = mk43(a); val y = mk43(1); return if (x is Ci43) \"${x == y} ${y == x} ${x == Ci43(1)}\" else \"no\" }", [(1, "true true true"), (2, "false false false"), (11, "no")]),
    ("sealed with a floating-point property", "sealed interface N44\ndata class D44(val d: Double) : N44\nfun m44(d: Double): N44 = D44(d)\nfun f(a: Int): String = \"${m44(0.0 / (a - 1)) == m44(Double.NaN)} ${m44(0.0) == m44(-0.0)}\"", [(1, "true false"), (2, "false false")]),
    ("a filter by equality", "sealed interface Sh45\ndata class Ci45(val r: Int) : Sh45\ndata class Sq45(val s: Int) : Sh45\nclass Pl45(val p: Int) : Sh45\ndata object No45 : Sh45\nobject Ob45 : Sh45\nfun mk45(i: Int): Sh45 = if (i < 10) Ci45(i) else if (i < 20) Sq45(i - 10) else if (i < 30) Pl45(i) else if (i < 40) No45 else Ob45\nfun f(a: Int): String { val w = mk45(a); return \"${listOf(mk45(1), mk45(2), mk45(1)).count { it == w }} ${listOf(mk45(1), mk45(2)).any { it == w }}\" }", [(1, "2 true"), (3, "0 false")]),
    ("a property of a class", "sealed interface Sh46\ndata class Ci46(val r: Int) : Sh46\ndata class Sq46(val s: Int) : Sh46\nclass Pl46(val p: Int) : Sh46\ndata object No46 : Sh46\nobject Ob46 : Sh46\nfun mk46(i: Int): Sh46 = if (i < 10) Ci46(i) else if (i < 20) Sq46(i - 10) else if (i < 30) Pl46(i) else if (i < 40) No46 else Ob46\nclass Bx46(var s: Sh46)\nfun f(a: Int): String { val b = Bx46(mk46(1)); val same = b.s == mk46(a); b.s = mk46(a); return \"$same ${b.s == mk46(a)}\" }", [(1, "true true"), (2, "false true")]),
    ("a generic function", "sealed interface Sh47\ndata class Ci47(val r: Int) : Sh47\ndata class Sq47(val s: Int) : Sh47\nclass Pl47(val p: Int) : Sh47\ndata object No47 : Sh47\nobject Ob47 : Sh47\nfun mk47(i: Int): Sh47 = if (i < 10) Ci47(i) else if (i < 20) Sq47(i - 10) else if (i < 30) Pl47(i) else if (i < 40) No47 else Ob47\nfun <T> eq47(x: T, y: T): Boolean = x == y\nfun f(a: Int): String = \"${eq47(mk47(a), mk47(1))}\"", [(1, "true"), (2, "false")])
  ];

  /// <summary>Those whose C# is compiled and run too: the keys, which the class's own <c>Equals</c> and <c>GetHashCode</c> compare there.</summary>
  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _compiled = [
    ("== of a sealed interface", "sealed interface Sh0\ndata class Ci0(val r: Int) : Sh0\ndata class Sq0(val s: Int) : Sh0\nclass Pl0(val p: Int) : Sh0\ndata object No0 : Sh0\nobject Ob0 : Sh0\nfun mk0(i: Int): Sh0 = if (i < 10) Ci0(i) else if (i < 20) Sq0(i - 10) else if (i < 30) Pl0(i) else if (i < 40) No0 else Ob0\nfun f(a: Int): String = \"${mk0(a) == mk0(1)} ${mk0(a) != mk0(1)} ${mk0(a) == mk0(a)}\"", [(1, "true false true"), (2, "false true true"), (11, "false true true"), (21, "false true false"), (31, "false true true"), (41, "false true true")]),
    ("an open class above", "open class Ba8(val t: Int)\ndata class De8(val k: Int) : Ba8(k)\ndata class Dd8(val k: Int, val z: Double) : Ba8(0)\nfun mb8(i: Int): Ba8 = if (i < 10) De8(i) else if (i < 20) Dd8(i, 0.0 / 0.0) else Ba8(i)\nfun f(a: Int): String = \"${mb8(a) == mb8(a)} ${mb8(a) == mb8(1)} ${listOf(mb8(1), mb8(11), mb8(21)).indexOf(mb8(a))}\"", [(1, "true true 0"), (2, "true false -1"), (11, "true false 1"), (21, "false false -1")]),
    ("a tree of itself", "sealed interface E12\ndata class Num12(val n: Int) : E12\ndata class Add12(val l: E12, val r: E12) : E12\nfun t12(n: Int): E12 = if (n == 0) Num12(7) else Add12(t12(n - 1), Num12(n))\nfun f(a: Int): String = \"${t12(a) == t12(3)} ${t12(a) == t12(a)} ${setOf(t12(a), t12(3)).size}\"", [(3, "true true 1"), (2, "false true 2")]),
    ("a data class in a set", "sealed interface Sh17\ndata class Ci17(val r: Int) : Sh17\ndata class Sq17(val s: Int) : Sh17\nclass Pl17(val p: Int) : Sh17\ndata object No17 : Sh17\nobject Ob17 : Sh17\nfun mk17(i: Int): Sh17 = if (i < 10) Ci17(i) else if (i < 20) Sq17(i - 10) else if (i < 30) Pl17(i) else if (i < 40) No17 else Ob17\ndata class H17(val s: Sh17, val n: Int)\nfun f(a: Int): String { val s = setOf(H17(mk17(a), 1), H17(mk17(1), 1), H17(mk17(11), 1)); return \"${s.size} ${H17(mk17(11), 1) in s} ${H17(mk17(a), 2) in s}\" }", [(1, "2 true false"), (2, "3 true false"), (11, "2 true false")]),
    ("a data class as a key", "sealed interface Sh18\ndata class Ci18(val r: Int) : Sh18\ndata class Sq18(val s: Int) : Sh18\nclass Pl18(val p: Int) : Sh18\ndata object No18 : Sh18\nobject Ob18 : Sh18\nfun mk18(i: Int): Sh18 = if (i < 10) Ci18(i) else if (i < 20) Sq18(i - 10) else if (i < 30) Pl18(i) else if (i < 40) No18 else Ob18\ndata class H18(val s: Sh18?)\nfun f(a: Int): String { val m = mutableMapOf<H18, Int>(); m[H18(mk18(1))] = 1; m[H18(mk18(a))] = 2; m[H18(null)] = 3; return \"${m.size} ${m[H18(mk18(1))]} ${m[H18(null)]}\" }", [(1, "2 2 3"), (2, "3 1 3")]),
    ("nested keys", "sealed interface Sh19\ndata class Ci19(val r: Int) : Sh19\ndata class Sq19(val s: Int) : Sh19\nclass Pl19(val p: Int) : Sh19\ndata object No19 : Sh19\nobject Ob19 : Sh19\nfun mk19(i: Int): Sh19 = if (i < 10) Ci19(i) else if (i < 20) Sq19(i - 10) else if (i < 30) Pl19(i) else if (i < 40) No19 else Ob19\nfun f(a: Int): String = \"${setOf(listOf(1) to mk19(a), listOf(1) to mk19(1)).size}\"", [(1, "1"), (2, "2")]),
    ("a set of the type", "sealed interface Sh20\ndata class Ci20(val r: Int) : Sh20\ndata class Sq20(val s: Int) : Sh20\nclass Pl20(val p: Int) : Sh20\ndata object No20 : Sh20\nobject Ob20 : Sh20\nfun mk20(i: Int): Sh20 = if (i < 10) Ci20(i) else if (i < 20) Sq20(i - 10) else if (i < 30) Pl20(i) else if (i < 40) No20 else Ob20\nfun f(a: Int): String = \"${setOf(mk20(a), mk20(1), mk20(31), No20).size} ${setOf(mk20(a)) == setOf(mk20(1))}\"", [(1, "2 true"), (2, "3 false"), (31, "2 false")]),
    ("File in a key", "import java.io.File\ndata class P26(val o: File, val n: Int)\nfun f(a: Int): String { val m = mutableMapOf(P26(File(\"a$a\"), 1) to \"x\"); m[P26(File(\"a1\"), 1)] = \"y\"; return \"${m.size} ${m[P26(File(\"a$a\"), 1)]} ${setOf(P26(File(\"a$a\"), 1), P26(File(\"a1\"), 2)).size}\" }", [(1, "1 y 2"), (2, "2 x 2")]),
    ("order in a key", "import java.nio.ByteBuffer\nimport java.nio.ByteOrder\ndata class Q32(val o: ByteOrder, val n: Int)\nfun f(a: Int): String = \"${setOf(Q32(ByteOrder.BIG_ENDIAN, a), Q32(ByteBuffer.allocate(1).order(), 1)).size}\"", [(1, "1"), (2, "2")]),
    ("Charset in a key", "import java.nio.charset.Charset\ndata class C35(val c: Charset)\nfun c35(i: Int): Charset = if (i == 1) Charsets.UTF_8 else Charsets.ISO_8859_1\nfun f(a: Int): String = \"${setOf(C35(c35(a)), C35(Charsets.UTF_8)).size}\"", [(1, "1"), (2, "2")]),
    ("a File below a sealed type", "import java.io.File\nsealed interface So37\ndata class Fi37(val f: File) : So37\ndata class Tx37(val t: String) : So37\nfun s37(a: Int): So37 = if (a < 5) Fi37(File(\"a$a\")) else Tx37(\"a$a\")\nfun f(a: Int): String = \"${s37(a) == s37(1)} ${listOf(s37(6), s37(1)).indexOf(s37(a))} ${setOf(s37(a), s37(1), s37(6)).size}\"", [(1, "true 1 2"), (2, "false -1 3"), (6, "false 0 2")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => _snippets.Concat(_compiled).SelectMany(snippet => snippet.Outcomes.Select(outcome
    => new TestCaseData(snippet.Source, outcome.Argument, outcome.Value).SetArgDisplayNames(snippet.Name, $"{outcome.Argument}")));

  [TestCaseSource(nameof(Snippets))]
  public void TheObjects_AreComparedAsKotlinDoes(string source, int argument, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [argument])), Is.EqualTo(expected));

  private static IEnumerable<TestCaseData> Compiled() => _compiled.Select(snippet => new TestCaseData(snippet.Source, snippet.Outcomes).SetArgDisplayNames(snippet.Name));

  [TestCaseSource(nameof(Compiled))]
  public void InCSharp_TheObjectsAreComparedAsKotlinDoes(string source, (int Argument, string Value)[] outcomes) {
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    var run = GeneratedCSharp.Compile(text, false).Method("f");
    Assert.That(outcomes.Select(outcome => run.Invoke(null, [outcome.Argument])), Is.EqualTo(outcomes.Select(outcome => outcome.Value)), text);
  }

  // No data class below the type: one reference test, no function of the module.
  [TestCase("class C(val n: Int)\nfun f(a: C, b: C): Boolean = a == b")]
  [TestCase("interface I\nclass C : I\nfun f(a: I, b: C): Boolean = a == b")]
  [TestCase("interface I\ndata class C(val n: Int) : I\nfun f(a: I, b: I): Boolean = a === b")]
  [TestCase("sealed interface I\ndata class C(val n: Int) : I\nobject N : I\nfun f(a: I): Boolean = a == N || N == a")]
  public void WhereIdentityIsKotlins_ItStays(string source) {
    var function = Import(source).Functions.Single(made => made.Name == "f");
    Assert.That(IrTree.Nodes(function.Body).Any(node => node is IrReferenceEquals) && !IrTree.Nodes(function.Body).Any(node => node is IrCall), Is.True);
  }

  private const string Own = "interface I\nclass O(val n: Int) : I {\n  override fun equals(other: Any?): Boolean = other is O && other.n == n\n}\n";

  // Compared by identity without a message before: the equality a class below declares is one only a call at run time selects.
  [TestCase(Own + "data class H(val s: I)\nfun f(a: H, b: H): Boolean = a == b", "== of an I, below which a class compares by its own equals")]
  [TestCase(Own + "fun f(a: List<I>, b: I): Boolean = a.contains(b)", "== of an I, below which a class compares by its own equals")]
  [TestCase(Own + "data class H(val s: I)\nfun f(s: Set<H>): Int = s.size", "which Kotlin compares by equals and hashCode")]
  [TestCase("sealed interface S\ndata class M(val g: MatchGroup) : S\nfun f(s: Set<S>): Int = s.size", "which Kotlin compares by equals and hashCode")]
  [TestCase("data class R(val r: Result<Int>)\nfun f(a: R, b: R): Boolean = a == b", "== of two Results")]
  [TestCase("fun f(a: Result<Int>, b: Result<Int>): Boolean = a == b", "== of two Results")]
  [TestCase("data class A(val n: Int)\ndata class B(val n: Int)\nfun f(a: A, b: B): Boolean = a == b", "which are never equal")]
  public void WhatIsNotComparedAsKotlinDoes_IsRefusedByName(string source, string message)
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics.Select(diagnostic => diagnostic.Message)), Does.Contain(message));

  // A data class nothing compares keeps C#'s own equality where its property has one the translation does not know.
  [Test]
  public void ADataClassWhosePropertyIsNotCompared_IsAcceptedWithoutAnEquality()
    => Assert.That(Import(Own + "data class H(val s: I)\nfun f(a: H): I = a.s").Types.OfType<IrClassType>().Single(type => type.Name == "H").Equality, Is.Null);

}
