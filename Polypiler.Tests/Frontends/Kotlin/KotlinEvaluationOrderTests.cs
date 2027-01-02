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
/// Kotlin's order of evaluation where a member reads its operands late: the container before the value of <c>in</c> (#4544), the
/// entries of a map one after the other (#4545), and a variable before a later operand that assigns it (#4590).
/// </summary>
[TestFixture]
public sealed class KotlinEvaluationOrderTests {

  /// <summary>The snippets, each with what <c>f(1)</c> gives under <c>kotlinc</c> 2.4.21 on JDK 27.</summary>
  private static readonly TestCaseData[] _snippets = [
    new TestCaseData("var log = \"\"\nfun s(x: Int): Int { log += x; return x * 10 }\nfun n(x: Int): Int? { log += x; return if (x > 2) null else x }\nfun l(x: Int): Set<Int?> { log += \"l$x\"; return setOf(x, null) }\n\nfun f(a: Int): String { val m = mapOf<Int?, Int>(n(a) to s(2), n(3) to s(4), null to s(5)); val p = null in l(a); val q = null !in setOf<Int?>(n(1), n(2)); val r = n(3) in l(6); val t = null in m; return \"$m $p $q $r $t $log\" }", "{1=20, null=50} true true true true 12345l112l63").SetArgDisplayNames("in: null among the keys"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nfun l(): List<Int> = listOf(c, 5)\n\nfun f(a: Int): String = \"${s(0) in l()} ${s(a) !in l()} $c\"", "true true 2").SetArgDisplayNames("in: a list made before the value"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String { val r = s(a) in s(2)..s(3); return \"$r $log\" }", "false 231").SetArgDisplayNames("in: the ends of a range before the value"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String { val r = s(a) in s(0) until s(3); val q = s(a) !in s(3) downTo s(0); return \"$r $q $log\" }", "true false 031301").SetArgDisplayNames("in: the ends of a range until and downTo"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String { val r = s(a) in s(0)..s(3) step s(1); return \"$r $log\" }", "true 0311").SetArgDisplayNames("in: a range with a step"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nclass B(val n: Int) { operator fun contains(x: Int): Boolean { log += \"c\"; return x == n } }\nfun b(): B { log += \"b\"; return B(c * 10) }\n\nfun f(a: Int): String { val r = s(a) in b(); val q = s(a) !in b(); return \"$r $q $log\" }", "false false b1cb1c").SetArgDisplayNames("in: an operator contains"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nfun l(): List<Int> { c = 7; return listOf(7) }\n\nfun f(a: Int): String = \"${c in l()} ${c in listOf(s(a), 8)}\"", "true true").SetArgDisplayNames("in: a variable the collection changes"),
    new TestCaseData("fun f(a: Int): String { var x = a; val r = x in x++..5; val q = x in 0..x--; return \"$r $q $x\" }", "true true 1").SetArgDisplayNames("in: a local a range changes"),
    new TestCaseData("fun f(a: Int): String { var x = a; val r = x++ in x..x; val q = ++x in x..9; return \"$r $q $x\" }", "false true 3").SetArgDisplayNames("in: the value steps a local of the range"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nfun m(): Map<Int, Int> { log += \"m\"; return mapOf(c to 1) }\nfun t(): String { log += \"t\"; return \"a$c\" }\n\nfun f(a: Int): String = \"${s(0) in m()} ${s(a).toString() in t()} ${\"a\" + s(a) !in t()} $log\"", "true false true m0t1t1").SetArgDisplayNames("in: a map and a string"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String { val r = s(a) in listOf(s(1), s(2)); val q = s(a) in setOf(10, 20); return \"$r $q $log\" }", "true true 1211").SetArgDisplayNames("in: a literal of a list"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String { val x = intArrayOf(5); val i = 0; val r = s(0) in listOf(x[i], c); return \"$r\" }", "true").SetArgDisplayNames("in: an array"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nfun l(): List<Int> = listOf(c)\n\nfun f(a: Int): String { val r = a.let { c = 5; it } in l(); val q = listOf(1, 2).map { s(it) }.size in l(); return \"$r $q\" }", "false false").SetArgDisplayNames("in: an inlined call on the left"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nfun l(): List<Int> = listOf(c, c + 9)\n\nfun f(a: Int): String { var n = 0; while (s(1) in l() && n < 5) n++; return \"$n $c\" }", "0 1").SetArgDisplayNames("in: a condition of a loop"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nfun l(): List<Int> = listOf(c * 10)\n\nfun f(a: Int): String = \"${a > 1 && s(1) in l()} $c ${a > 0 && s(1) in l()} $c\"", "false 0 false 1").SetArgDisplayNames("in: right of and"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nfun e(x: Long): Long { log += x; return x }\n\nfun f(a: Int): String { val r = e(a.toLong()) in e(0L)..e(2L); return \"$r $log\" }", "true 021").SetArgDisplayNames("in: the ends of a range of Long"),
    new TestCaseData("val S = setOf(\"a\", \"b\")\n\nfun f(a: Int): String { val t = if (a > 0) \"A\" else \"C\"; return \"${t.lowercase() in S} ${a in 1..3} ${a + 1 !in listOf(a, 2)}\" }", "true true false").SetArgDisplayNames("in: a value without an effect"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String = mapOf(c to s(2), c to s(4)).toString()", "{0=20, 1=40}").SetArgDisplayNames("map: the values between the keys"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String = mapOf(Pair(c, s(2)), Pair(c, s(a))).toString()", "{0=20, 1=10}").SetArgDisplayNames("map: Pair entries"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String { val m = mutableMapOf(s(1) to s(2), s(3) to s(4)); m[a] = 5; return \"$m $log\" }", "{10=20, 30=40, 1=5} 1234").SetArgDisplayNames("map: effects in order"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String { val m = hashMapOf(c + 40 to s(2), c + 3 to s(4), c + 17 to s(5)); return \"$m $log\" }", "{40=20, 19=50, 4=40} 245").SetArgDisplayNames("map: hashMapOf"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String { val m = linkedMapOf(\"k$c\" to s(2), \"k$c\" to s(4)); return \"$m ${m.size}\" }", "{k0=20, k1=40} 2").SetArgDisplayNames("map: linkedMapOf of strings"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String = mapOf(c to listOf(1, 2).map { s(it) }, c to listOf(a)).toString()", "{0=[10, 20], 2=[1]}").SetArgDisplayNames("map: an inlined call as a value"),
    new TestCaseData("fun f(a: Int): String { var i = a; return mapOf(i++ to i++, i++ to i, i to --i).toString() }", "{1=2, 3=4, 4=3}").SetArgDisplayNames("map: a local stepped"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String { val m = mapOf(\"x\" to s(1), \"y\" to s(2), \"x\" to s(3)); return \"$m $log\" }", "{x=30, y=20} 123").SetArgDisplayNames("map: an equal key again"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String = \"${s(9)}${mapOf(c to s(2), c to s(4))}$log\"", "90{1=20, 2=40}924").SetArgDisplayNames("map: after an operand"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nval M = mapOf(c to s(2), c to s(4))\n\nfun f(a: Int): String = \"$M $c\"", "{0=20, 1=40} 2").SetArgDisplayNames("map: in a property of the file"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nfun g(x: Int, m: Map<Int, Int>, y: Int): String = \"$x $m $y\"\n\nfun f(a: Int): String = g(c, mapOf(c to s(2), c to s(4)), c)", "0 {0=20, 1=40} 2").SetArgDisplayNames("map: in the arguments of a call"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String { var r = \"\"; for (i in 0 until 2) if (i > 0 && mapOf(c to s(1), c to s(2)).size == 2) r += c; return r + log }", "212").SetArgDisplayNames("map: as a default and in a condition"),
    new TestCaseData("fun f(a: Int): String { var x = 3; return \"${x.coerceIn(x++, 9)} $x\" }", "3 4").SetArgDisplayNames("bounds: an Int a bound changes"),
    new TestCaseData("fun f(a: Int): String { var d = 2.5; return \"${d.coerceIn(1.0.let { d = 9.0; 1.0 }, 20.0) == 2.5} ${d == 9.0}\" }", "true true").SetArgDisplayNames("bounds: a Double changed in a lambda"),
    new TestCaseData("fun f(a: Int): String { var y = a; val r = 0.coerceIn(y, y++ + 5); val q = 9.coerceIn(y++, y); return \"$r $q $y\" }", "1 3 3").SetArgDisplayNames("bounds: the low bound the high one changes"),
    new TestCaseData("fun f(a: Int): String { var x = 30L; var s: Short = 4; val r = x.coerceIn(0L, x-- + 1L); val q = s.coerceIn(1, s++); return \"$r $q $x $s\" }", "30 4 29 5").SetArgDisplayNames("bounds: a Long and a Short"),
    new TestCaseData("fun f(a: Int): String { var d = 2.5; val r = d.coerceAtLeast(1.0.let { d = 0.5; 1.0 }); val q = d.coerceAtMost(1.0.let { d = 7.0; 1.0 }); return \"${r == 2.5} ${q == 0.5}\" }", "true true").SetArgDisplayNames("bounds: coerceAtLeast of a Double"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\n\nfun f(a: Int): String { c = 3; return \"${c.coerceIn(s(0), 9)} $c ${5.coerceIn(c, s(1))}\" }", "3 4 5").SetArgDisplayNames("bounds: a property of the file"),
    new TestCaseData("fun f(a: Int): String { var x = 3; fun up(): Int { x += 5; return 1 }; return \"${x.coerceIn(up(), 99)} $x\" }", "3 8").SetArgDisplayNames("bounds: changed by a local function"),
    new TestCaseData("fun f(a: Int): String { var d = 2.5f; val r = d.coerceIn(1.0f, 9.0f.let { d = 8.0f; 9.0f }); return \"${r == 2.5f}\" }", "true").SetArgDisplayNames("bounds: a Float"),
    new TestCaseData("fun f(a: Int): String { var x = a; x += 4; var lo = 2; lo += a; return \"${x.coerceIn(lo, 9)} ${x.coerceIn(lo + 3, lo + 4)}\" }", "5 6").SetArgDisplayNames("bounds: nothing changed"),
    new TestCaseData("fun f(a: Int): String { var y = 5; return try { \"${a.coerceIn(y, y-- - 2)}\" } catch (e: IllegalArgumentException) { \"${e.message} $y\" } }", "Cannot coerce value to an empty range: maximum 3 is less than minimum 5. 4").SetArgDisplayNames("bounds: an empty range changed"),
    new TestCaseData("fun f(a: Int): String { var x = a; val r = x++ in x..x + 1; val q = x++ in x until x + 1; val t = x++ in x downTo x; val u = x++ in x..x step 1; return \"$r $q $t $u $x\" }", "false false true true 5").SetArgDisplayNames("in: variables at the ends the value steps"),
    new TestCaseData("fun f(a: Int): String { var x = a; val r = x++ in x - 1..x - 1; val q = ++x in x - 9..x; val t = x-- in -x..x; return \"$r $q $t $x\" }", "false true false 2").SetArgDisplayNames("in: variables in an operand of the ends"),
    new TestCaseData("fun f(a: Int): String { var r = 1..3; var l = listOf(1); val p = a.let { r = 5..6; it } in r; val q = a.let { l = listOf(7); it } in l; return \"$p $q ${r.first} $l\" }", "true true 5 [7]").SetArgDisplayNames("in: a range in a variable replaced"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nfun l(): List<Int> { log += \"l\"; return listOf(c) }\n\nfun f(a: Int): String = \"$c ${s(0) in l()} $c ${s(5)} ${s(a) in l()} $log\"", "0 true 1 50 false l05l1").SetArgDisplayNames("in: behind other operands"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nfun g(x: Int, y: Boolean, z: Int): String = \"$x $y $z\"\n\nfun f(a: Int): String { var x = a; return g(x++, x in 2..3, x++) + g(s(2), a in setOf(c, 1), c) }", "1 true 220 true 1").SetArgDisplayNames("in: behind an operand, a pure test"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nfun l(x: Int): List<Int> { log += \"l$x\"; return listOf(x) }\n\nfun f(a: Int): String = \"${s(1) in l(2) || s(2) in l(20) && s(3) !in l(3) || s(4) in l(1)} $log\"", "true l21l202l33").SetArgDisplayNames("in: a chain"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nval g: List<Int> get() { log += \"g\"; return listOf(c) }\nclass B { val h: List<Int> get() { log += \"h\"; return listOf(c) } }\n\nfun f(a: Int): String { val b = B(); return \"${s(0) in g} ${s(a) in b.h} $log\" }", "true false g0h1").SetArgDisplayNames("in: a property with a getter"),
    new TestCaseData("fun f(a: Int): String { var x = a; val up = { k: Int -> x += k; x }; val r = x in listOf(up(4), 0); val q = x in 0..up(1); return \"$r $q $x\" }", "true true 6").SetArgDisplayNames("in: an assigned function value"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nfun l(): List<Int> { log += \"l\"; return listOf(c) }\n\nfun f(a: Int): String = try { \"${intArrayOf(1)[a] in l()}\" } catch (e: IndexOutOfBoundsException) { log }", "l").SetArgDisplayNames("in: a value that throws"),
    new TestCaseData("fun f(a: Int): String { var x = a; val r = x.let { x = 5; it }; val q = x.also { x = it + 1 }; return \"$r $q $x\" }", "1 5 6").SetArgDisplayNames("read before: let of a variable it assigns"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nclass B(val n: Int) { fun g(x: Int, y: Int, z: Int): String = \"$n$x$y$z\" }\n\nfun f(a: Int): String { var b = B(1); var y = a; return b.g(y++, y, y++) + b.g(y, y.let { b = B(7); y = 0; 3 }, y) + b.n }", "112213307").SetArgDisplayNames("read before: a method of a class"),
    new TestCaseData("fun f(a: Int): String { var t = \"abcabc\"; val r = t.indexOf(\"c\", 2.let { t = \"c\"; it + 1 }); val q = t.padEnd(t.length + 3, '.'); return \"$r $q $t\" }", "5 c... c").SetArgDisplayNames("read before: a string"),
    new TestCaseData("fun f(a: Int): String { var l = listOf(1, 2, 3); val r = l.getOrElse(a) { l = listOf(9); 7 }; val q = l.getOrElse(5) { l = listOf(8); l[0] }; return \"$r $q $l\" }", "2 8 [8]").SetArgDisplayNames("read before: a list"),
    new TestCaseData("fun f(a: Int): String { var l = listOf(1, 2, 3); val r = l.map { l = listOf(9); it * 2 }; var n = a; val q = n.coerceAtLeast(n-- + 1); return \"$r $l $q $n\" }", "[2, 4, 6] [9] 2 0").SetArgDisplayNames("read before: folded over"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nval g: Int get() { c += 2; return c }\n\nfun f(a: Int): String { val m = mapOf(g to c, g to c, 1 + 1 to g); return \"$m\" }", "{2=6, 4=4}").SetArgDisplayNames("map: a property between"),
    new TestCaseData("fun g(a: Boolean, b: Boolean, c: Boolean, d: Boolean): Int = (if (a) 1 else 0) + (if (b) 2 else 0) + (if (c) 4 else 0) + (if (d) 8 else 0)\n\nfun f(a: Int): String = \"${g(a in 1..3, a + 1 in 3..4, a in -a..a + 1, a !in listOf(a))} ${a in 0..1 == a in 1..2} ${!(a in 2..3) && a in 1..1 || a in 5..6}\"", "5 true true").SetArgDisplayNames("in: many without a call"),
    new TestCaseData("fun g(vararg b: Boolean): Int = b.count { it }\n\nfun f(a: Int): String { var x = a; x += 1; return \"${g(x + 0 in 0..0, x + 1 in 1..2, x + 2 in 2..4, x + 3 in 3..3, x + 4 in 4..5, x + 5 in 5..7, x + 6 in 6..6, x + 7 in 7..8, x + 8 in 8..10, x + 9 in 9..9, x + 10 in 10..11, x + 11 in 11..13, x + 12 in 12..12, x + 13 in 13..14, x + 14 in 14..16, x + 15 in 15..15, x + 16 in 16..17, x + 17 in 17..19, x + 18 in 18..18, x + 19 in 19..20)}\" }", "6").SetArgDisplayNames("in: twenty arguments"),
    new TestCaseData("var c = 0\nvar log = \"\"\nfun s(x: Int): Int { c++; log += x; return x * 10 }\nclass V(val n: Int) { operator fun plus(o: Int): Int { log += \"p\"; return n + o } }\nfun l(): List<Int> { log += \"l\"; return listOf(c) }\n\nfun f(a: Int): String { val v = V(-1); return \"${v + 1 in l()} $log\" }", "true lp").SetArgDisplayNames("in: an operator of a class at a part"),
  ];

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [TestCaseSource(nameof(_snippets))]
  public void TheValue_IsKotlincs(string source, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [1])), Is.EqualTo(expected));

  [TestCaseSource(nameof(_snippets))]
  public void InCSharp_TheValueIsKotlincs(string source, string expected)
    => Assert.That(GeneratedCSharp.Compile(LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content, false).Method("f").Invoke(null, [1]), Is.EqualTo(expected));

  [TestCase("val S = setOf(\"a\", \"b\")\nfun g(t: String): String = t\nfun f(t: String): Boolean = g(t) in S", "operand", TestName = "{m}(a set of the file)")]
  [TestCase("fun g(t: Int): Int = t\nfun f(t: Int): Boolean = g(t) in 1..t - 1", "operand", TestName = "{m}(ends nothing changes)")]
  [TestCase("fun g(t: Int): Int = t\nfun f(t: Int): String = \"${mapOf(1 to g(t), 2 to g(t + 1))}\"", "map_1", TestName = "{m}(constant keys)")]
  [TestCase("fun g(t: Int): Int = t\nfun f(t: Int): Int { var x = t; x += 1; return x.coerceIn(g(1), g(9)) }", "operand", TestName = "{m}(bounds that change nothing)")]
  [TestCase("fun g(t: Int): Int = t\nfun f(t: Int): Boolean = g(t) in -t..t * 2 + 1", "operand", TestName = "{m}(ends computed from a parameter)")]
  [TestCase("fun g(t: Int): Int = t\nfun f(t: Int): Boolean = g(t) in 0 until t", "operand", TestName = "{m}(until)")]
  [TestCase("fun g(t: Int): Int = t\nfun f(t: Int): Boolean = g(t) in t - 3..<t", "operand", TestName = "{m}(an open end)")]
  [TestCase("fun g(t: Int): Int = t\nfun f(t: Int): Boolean = g(t) in t downTo 0", "operand", TestName = "{m}(downTo)")]
  [TestCase("fun g(t: Int): Int = t\nobject K { const val N = 4 }\nfun f(t: Int): Boolean = g(t) in 0..K.N", "operand", TestName = "{m}(a constant of an object)")]
  [TestCase("fun g(t: Int): Int = t\nfun f(t: Int): Boolean { var x = t; x += 1; return g(t) in listOf(x, -x) }", "operand", TestName = "{m}(a literal of a variable)")]
  [TestCase("fun g(t: Int): Int = t\nfun f(t: Int): Int { var x = t; val up = { k: Int -> k + 1 }; x += 1; return if (x in listOf(1, t)) x else up(x) }", "operand", TestName = "{m}(a variable and a literal)")]
  [TestCase("fun g(t: IntArray): Boolean = t[0] in setOf(0, 2, 3)\nfun f(t: Int): Boolean = g(intArrayOf(t))", "operand", TestName = "{m}(a literal of constants)")]
  public void WhereTheProgramCannotTell_NothingIsHeld(string source, string held) {
    var function = Import(source).Functions.Single(candidate => candidate.Name == (source.Contains("t[0]", StringComparison.Ordinal) ? "g" : "f"));
    Assert.That(function.Locals.Select(local => local.Name), Has.None.StartsWith(held).And.None.EqualTo("map"));
  }
}
