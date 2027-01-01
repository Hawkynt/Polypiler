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
/// A variable or a property of a nullable type keeps its null where a lambda or a branch ends in it, and is a value where the
/// flow of control proves it (#4639); the text of a nullable value of any type (#4494).
/// </summary>
[TestFixture]
public sealed class KotlinNullFlowTests {

  /// <summary>Two functions that give null for 1.</summary>
  private const string Given = "fun g(n: Int): String? = if (n > 1) \"g$n\" else null\nfun i(n: Int): Int? = if (n > 1) n else null\n";

  /// <summary>The snippets, each with what <c>f(1)</c> gives under <c>kotlinc</c> 2.4.21 on JDK 27.</summary>
  private static readonly TestCaseData[] _snippets = [
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(1, 2, 3).mapNotNull { val q = g(it); q }}\" }", "[g2, g3]").SetArgDisplayNames("lambda: mapNotNull of a string"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(1, 2, 3).mapNotNull { val q = i(it); q }}\" }", "[2, 3]").SetArgDisplayNames("lambda: mapNotNull of a number"),
    new TestCaseData(Given + "data class P(val n: Int)\nfun p(n: Int): P? = if (n > 1) P(n) else null\nfun f(a: Int): String { return \"${listOf(1, 2, 3).mapNotNull { val q = p(it); q }}\" }", "[P(n=2), P(n=3)]").SetArgDisplayNames("lambda: mapNotNull of an object"),
    new TestCaseData(Given + "fun p(n: Int): List<Int>? = if (n > 1) listOf(n) else null\nfun f(a: Int): String { return \"${listOf(1, 2, 3).mapNotNull { val q = p(it); q }}\" }", "[[2], [3]]").SetArgDisplayNames("lambda: mapNotNull of a list"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${mapOf(1 to 2, 2 to 3).mapNotNull { (k, v) -> val q = g(k); q }}\" }", "[g2]").SetArgDisplayNames("lambda: mapNotNull of a map"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${a.let { val q = g(it); q } == null}\" }", "true").SetArgDisplayNames("lambda: let of a string"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${a.let { val q = i(it); q } == null}\" }", "true").SetArgDisplayNames("lambda: let of a number"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return a.let { val q = g(it); q } ?: \"none\" }", "none").SetArgDisplayNames("lambda: let into an elvis"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val s: String? = \"x\"; val r = s?.let { val q = g(a); q }; return \"$r\" }", "null").SetArgDisplayNames("lambda: safe let"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(1, 2, 3).firstNotNullOfOrNull { val q = g(it); q }}\" }", "g2").SetArgDisplayNames("lambda: firstNotNullOfOrNull"),
    new TestCaseData(Given + "fun h(s: String?): String = \"${1.let { s }}\"\nfun f(a: Int): String { return h(null) + h(\"x\") }", "nullx").SetArgDisplayNames("lambda: a parameter of the function"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); val r = listOf(1, 2).mapNotNull { q }; return \"$r\" }", "[]").SetArgDisplayNames("lambda: a variable around the lambda"),
    new TestCaseData(Given + "class C(val s: String?) { fun h(): String = \"${1.let { s }}\" }\nfun f(a: Int): String { return \"${C(null).h()} ${C(\"v\").h()}\" }", "null v").SetArgDisplayNames("lambda: a property"),
    new TestCaseData(Given + "class C { var s: String? = null; fun h(): String = \"${1.let { s }}\" }\nfun f(a: Int): String { val c = C(); val x = c.h(); c.s = \"v\"; return \"$x ${c.h()}\" }", "null v").SetArgDisplayNames("lambda: a mutable property"),
    new TestCaseData(Given + "var cache: String? = null\nfun h(): String = \"${1.let { cache }}\"\nfun f(a: Int): String { val x = h(); cache = \"c\"; return \"$x ${h()}\" }", "null c").SetArgDisplayNames("lambda: a property of the file"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val r = runCatching { val q = g(a); q }.getOrNull(); return \"$r\" }", "null").SetArgDisplayNames("lambda: runCatching"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return listOf(1, 2).joinToString { val q = g(it); \"$q\" } }", "null, g2").SetArgDisplayNames("lambda: joinToString of a found value"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val h = { n: Int -> val q = g(n); q }; return \"${h(1)} ${h(2)}\" }", "null g2").SetArgDisplayNames("lambda: a function value"),
    new TestCaseData(Given + "fun <T> on(n: Int, h: (Int) -> T): T = h(n)\nfun f(a: Int): String { return \"${on(a) { val q = g(it); q }} ${on(2) { val q = g(it); q }}\" }", "null g2").SetArgDisplayNames("lambda: a generic function of the program"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val r = a.let { val q = g(it); if (it < 5) return@let q; \"z\" }; return \"$r\" }", "null").SetArgDisplayNames("lambda: a labelled return of a variable"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(1, 2, 7).mapNotNull { val q = g(it); if (it < 5) return@mapNotNull q; \"z\" }}\" }", "[g2, z]").SetArgDisplayNames("lambda: a labelled return in mapNotNull"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(1, 2, 7).mapNotNull { if (it < 5) return@mapNotNull g(it); \"z\" }}\" }", "[g2, z]").SetArgDisplayNames("lambda: a labelled return of a call"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(1, 2, 7).mapNotNull { if (it > 5) return@mapNotNull null; val q = g(it); q }}\" }", "[g2]").SetArgDisplayNames("lambda: a labelled return of null, a variable last"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(1, 2, 7).mapNotNull { val q = g(it); if (it > 5) \"z\" else q }}\" }", "[g2, z]").SetArgDisplayNames("branch: if with a variable"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(1, 2, 7).mapNotNull { val q = g(it); if (it < 5) q else \"z\" }}\" }", "[g2, z]").SetArgDisplayNames("branch: if with a variable first"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(1, 2, 7).mapNotNull { if (it > 5) { val z = \"z\"; z } else { val q = g(it); q } }}\" }", "[g2, z]").SetArgDisplayNames("branch: blocks"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(1, 2, 7).mapNotNull { val q = g(it); when (it) { 7 -> \"z\"; else -> q } }}\" }", "[g2, z]").SetArgDisplayNames("branch: when"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(1, 2, 7).mapNotNull { when (it) { 7 -> 9; else -> { val q = i(it); q } } }}\" }", "[2, 9]").SetArgDisplayNames("branch: when of blocks of numbers"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); val r = if (a > 5) { val z = \"z\"; z } else { q }; return \"$r\" }", "null").SetArgDisplayNames("branch: val of an if"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = i(a); val r = when (a) { 7 -> 9; else -> q }; return \"$r\" }", "null").SetArgDisplayNames("branch: val of a when"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); val r = try { \"${1 / (a - 1)}\" } catch (e: ArithmeticException) { q }; return \"$r\" }", "null").SetArgDisplayNames("branch: val of a try"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val r = when (a) { 7 -> 9; else -> i(a) }; return \"$r\" }", "null").SetArgDisplayNames("branch: a call in the else"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(1, 2).map { val q = g(it); if (q == null) return@map \"n\"; q }}\" }", "[n, g2]").SetArgDisplayNames("proved: early return"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); return if (q != null) listOf(1).map { q }.toString() else \"n\" }", "[g2]").SetArgDisplayNames("proved: if not null"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); return if (q == null) \"n\" else listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: if null else"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); return if (a == 1 && q != null) listOf(1).map { q }.toString() else \"n\" }", "[g2]").SetArgDisplayNames("proved: and"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (a == 9 || q == null) return \"n\"; return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: or returns"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (!(q != null)) return \"n\"; return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: not"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); q ?: return \"n\"; return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: elvis return"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); val z = q!!.length; return listOf(z).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: not-null assertion"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); requireNotNull(q); return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: requireNotNull"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); checkNotNull(q); return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: checkNotNull"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); require(q != null); return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: require of a condition"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); check(q != null && a == 1); return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: check of a condition"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q.isNullOrEmpty()) return \"n\"; return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: isNullOrEmpty"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q?.length != null) return listOf(1).map { q }.toString(); return \"n\" }", "[g2]").SetArgDisplayNames("proved: a safe call compared"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q == \"g2\") return listOf(1).map { q }.toString(); return \"n\" }", "[g2]").SetArgDisplayNames("proved: equal to a constant"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); return when (q) { null -> \"n\"; else -> listOf(1).map { q }.toString() } }", "[g2]").SetArgDisplayNames("proved: when null else"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); return when { q == null -> \"n\"; else -> listOf(1).map { q }.toString() } }", "[g2]").SetArgDisplayNames("proved: when without a subject"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q == null) throw IllegalStateException(\"x\"); return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: throw"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q == null) error(\"x\"); return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: error"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var s = \"\"; for (k in 1..3) { val q = g(k); if (q == null) continue; s += listOf(1).map { q } }; return s }", "[g2][g3]").SetArgDisplayNames("proved: continue in a loop"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var s = \"\"; for (k in 2..3) { val q = g(k); if (q == null) break; s += listOf(1).map { q } }; return s }", "[g2][g3]").SetArgDisplayNames("proved: break in a loop"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var k = 2; var s = \"\"; var q = g(k); while (q != null) { s += 1.let { val z = q; z }; k--; q = g(k) }; return s }", "g2").SetArgDisplayNames("proved: while not null"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(a); if (q == null) q = \"d\"; return listOf(1).map { val z = q; z }.toString() }", "[d]").SetArgDisplayNames("proved: assigned a constant"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(a); q = q ?: \"d\"; val z = q; return listOf(1).map { z }.toString() }", "[d]").SetArgDisplayNames("proved: assigned an elvis"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q: String?; if (a == 1) q = \"x\" else q = \"y\"; return listOf(1).map { q }.toString() }", "[x]").SetArgDisplayNames("proved: both branches assign"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q == null) return \"n\"; val z = q; return listOf(1).map { z }.toString() }", "[g2]").SetArgDisplayNames("proved: an alias"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q == null) return \"n\"; return listOf(1).map { val z = q; z }.toString() }", "[g2]").SetArgDisplayNames("proved: an alias in the lambda"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q == null) return \"n\"; return listOf(1).map { q.let { it } }.toString() }", "[g2]").SetArgDisplayNames("proved: a parameter it"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(2, 3).sumOf { val q = i(it); if (q == null) return@sumOf 0; q }}\" }", "5").SetArgDisplayNames("proved: numbers summed"),
    new TestCaseData(Given + "class C(val s: String?) { fun h(): String { if (s == null) return \"n\"; return listOf(1).map { s }.toString() } }\nfun f(a: Int): String { return C(\"v\").h() }", "[v]").SetArgDisplayNames("proved: a property"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(a + 1); if (q == null) return \"n\"; q = g(a); val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: assigned again"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var s = \"\"; var q = g(3); if (q == null) return \"n\"; for (k in 1..2) { val r = 1.let { q }; s += \"$r \"; q = g(k) }; return s }", "g3 null ").SetArgDisplayNames("unproved: assigned in a loop"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); if (a == 5) { if (q == null) return \"n\" }; val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: one branch proves"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); return if (a == 1 || q != null) \"${a.let { q }}\" else \"n\" }", "null").SetArgDisplayNames("unproved: or"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q == null) return \"n\"; val r = 1.let { val q = g(a); q }; return \"$r $q\" }", "null g2").SetArgDisplayNames("unproved: shadowed"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); val z = g(2); if (z == null) return \"n\"; val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: the test of another"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); while (true) { if (a == 1) break; if (q == null) return \"n\" }; val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: break before the proof"),
    new TestCaseData(Given + "fun s1(a: Int) { if (a == 1) throw IllegalStateException(\"x\") }\nfun f(a: Int): String { var q = g(2); if (q == null) return \"n\"; try { q = g(a); s1(a) } catch (e: IllegalStateException) { }; val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: in a catch"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); var s = \"\"; if (q != null) s += q; val r = 1.let { q }; return \"$r$s\" }", "null").SetArgDisplayNames("unproved: after the if"),
    new TestCaseData(Given + "fun h(x: List<Int>?): String = (x?.map { it + 1 }).toString()\nfun f(a: Int): String { return h(null) + h(listOf(1)) }", "null[2]").SetArgDisplayNames("text: a list mapped"),
    new TestCaseData(Given + "fun h(x: List<Int>?): String = x.toString()\nfun f(a: Int): String { return h(null) + h(listOf(1)) }", "null[1]").SetArgDisplayNames("text: a list"),
    new TestCaseData(Given + "fun h(x: Map<Int, Int>?): String = x.toString()\nfun f(a: Int): String { return h(null) + h(mapOf(1 to 2)) }", "null{1=2}").SetArgDisplayNames("text: a map"),
    new TestCaseData(Given + "fun h(x: Pair<Int, Int>?): String = x.toString()\nfun f(a: Int): String { return h(null) + h(1 to 2) }", "null(1, 2)").SetArgDisplayNames("text: a pair"),
    new TestCaseData(Given + "data class D(val n: Int)\nfun h(x: D?): String = x.toString()\nfun f(a: Int): String { return h(null) + h(D(2)) }", "nullD(n=2)").SetArgDisplayNames("text: a data class"),
    new TestCaseData(Given + "class D(val n: Int) { override fun toString(): String = \"d$n\" }\nfun h(x: D?): String = x.toString()\nfun f(a: Int): String { return h(null) + h(D(2)) }", "nulld2").SetArgDisplayNames("text: a class with a toString"),
    new TestCaseData(Given + "enum class E { A, B }\nfun h(x: E?): String = x.toString()\nfun f(a: Int): String { return h(null) + h(E.B) }", "nullB").SetArgDisplayNames("text: an enum"),
    new TestCaseData(Given + "fun h(x: java.io.File?): String = x.toString()\nfun f(a: Int): String { return h(null) + h(java.io.File(\"q\")) }", "nullq").SetArgDisplayNames("text: a file"),
    new TestCaseData(Given + "fun h(x: List<Int>?): String = x?.toString() ?: \"none\"\nfun f(a: Int): String { return h(null) + h(listOf(1)) }", "none[1]").SetArgDisplayNames("text: a safe call"),
    new TestCaseData(Given + "fun h(x: Char?): String = x.toString()\nfun f(a: Int): String { return h(null) + h('c') }", "nullc").SetArgDisplayNames("text: a character"),
    new TestCaseData(Given + "var c = 0\nfun n(a: Int): List<Int>? { c++; return if (a > 1) listOf(a) else null }\nfun f(a: Int): String { val r = n(a).toString(); return \"$r $c\" }", "null 1").SetArgDisplayNames("text: a list evaluated once"),
    new TestCaseData(Given + "fun h(s: String?): String = s.let { it ?: \"none\" }\nfun f(a: Int): String { return h(null) + h(\"x\") }", "nonex").SetArgDisplayNames("let of null: a parameter that may be null"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${g(a).let { it == null }} ${g(2).let { it == null }}\" }", "true false").SetArgDisplayNames("let of null: a call that may give null"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var s = \"\"; val r = g(a).also { s += \"$it\" }; return \"$r $s\" }", "null null").SetArgDisplayNames("let of null: also"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${g(a).takeIf { it == null }} ${g(2).takeIf { it != null }} ${g(2).takeUnless { it != null }}\" }", "null g2 null").SetArgDisplayNames("let of null: takeIf"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${i(a).let { (it ?: 5) + 1 }}\" }", "6").SetArgDisplayNames("let of null: a number"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q == null) return \"n\"; return \"${q.let { it.length }} ${listOf(1).map { q.let { z -> z } }}\" }", "2 [g2]").SetArgDisplayNames("let of null: a proved one"),
    new TestCaseData(Given + "class D(val s: String?)\nfun h(d: D): String { if (d.s == null) return \"n\"; return d.s.let { listOf(1).map { _ -> it } }.toString() }\nfun f(a: Int): String { return h(D(\"v\")) }", "[v]").SetArgDisplayNames("let of null: a member of the value"),
    new TestCaseData(Given + "class D(val s: String?)\nfun h(d: D): String { if (d.s == null) return \"n\"; return listOf(1).map { d.s }.toString() }\nfun f(a: Int): String { return h(D(\"v\")) + h(D(null)) }", "[v]n").SetArgDisplayNames("proved: a member"),
    new TestCaseData(Given + "class D(val s: String?)\nfun f(a: Int): String { return listOf(D(\"v\"), D(null)).map { if (it.s == null) return@map \"n\"; it.s }.toString() }", "[v, n]").SetArgDisplayNames("proved: a member, returned in the lambda"),
    new TestCaseData(Given + "class D(val s: String?)\nfun f(a: Int): String { return listOf(D(\"v\"), D(null)).mapNotNull { it.s }.toString() }", "[v]").SetArgDisplayNames("lambda: a member"),
    new TestCaseData(Given + "class D(var s: String?)\nfun f(a: Int): String { val d = D(null); val r = 1.let { d.s }; d.s = \"w\"; return \"$r ${1.let { d.s }}\" }", "null w").SetArgDisplayNames("lambda: a member of a mutable property"),
    new TestCaseData(Given + "class D(val s: String?)\nfun f(a: Int): String { val d = D(null); val r = if (a > 5) { val z = \"z\"; z } else { d.s }; return \"$r\" }", "null").SetArgDisplayNames("branch: a member in the else"),
    new TestCaseData(Given + "class D(val s: String?)\nfun f(a: Int): String { val d = D(\"v\"); val r = if (d.s == null) { val z = \"z\"; z } else { d.s }; return listOf(1).map { r }.toString() }", "[v]").SetArgDisplayNames("branch: a proved member in the else"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val r = if (a == 5) { val z = \"z\"; z } else if (a == 6) \"y\" else { g(a) }; return \"$r\" }", "null").SetArgDisplayNames("branch: three branches, null in the last"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val r = when (a) { 7 -> \"x\"; else -> if (a == 2) { \"z\" } else { val q = g(a); q } }; return \"$r\" }", "null").SetArgDisplayNames("branch: nested branches"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val r = when (a) { 7 -> listOf(\"x\"); else -> emptyList() }; return \"$r\" }", "[]").SetArgDisplayNames("branch: a list that waits for its type"),
    new TestCaseData(Given + "fun d(): String = \"d\"\nfun f(a: Int): String { var q = g(a); if (q == null) q = d(); return listOf(1).map { val z = q; z }.toString() }", "[d]").SetArgDisplayNames("proved: a function of the program assigned"),
    new TestCaseData(Given + "fun h(p: String): String { var q = g(1); if (q == null) q = p; val z = q; return listOf(1).map { z }.toString() }\nfun f(a: Int): String { return h(\"p\") }", "[p]").SetArgDisplayNames("proved: a parameter assigned"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (!q.isNullOrBlank()) return listOf(1).map { q }.toString(); return \"n\" }", "[g2]").SetArgDisplayNames("proved: isNullOrBlank negated"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = try { g(a + 1) } catch (e: IllegalStateException) { null }; if (q == null) return \"n\"; return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: try that returns"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(2); do { if (q == null) return \"n\"; q = g(3) } while (q == null); val z = q; return listOf(1).map { z }.toString() }", "[g3]").SetArgDisplayNames("proved: a do-while loop"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return when (val q = g(a + 1)) { null -> \"n\"; else -> listOf(1).map { q }.toString() } }", "[g2]").SetArgDisplayNames("proved: when with a variable"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var s = \"\"; outer@ for (k in 1..3) { for (j in 1..1) { val q = g(k); if (q == null) continue@outer; s += listOf(1).map { q } } }; return s }", "[g2][g3]").SetArgDisplayNames("proved: a labelled continue"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); outer@ while (true) { while (true) { if (a == 1) break@outer; if (q == null) return \"n\" } }; val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: a labelled break"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); for (k in 5..a) { if (q == null) return \"n\" }; val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: after a loop that may not run"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var s = \"\"; val q = g(a); try { if (q == null) throw IllegalStateException(\"x\") } catch (e: IllegalStateException) { s = \"c\" } finally { s += \"${1.let { q }}\" }; return s }", "cnull").SetArgDisplayNames("unproved: in a finally"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(2); if (q == null) return \"n\"; listOf(1).forEach { q = null }; val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: assigned by a lambda"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(2); fun z() { q = null }; if (q == null) return \"n\"; z(); val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: assigned by a local function"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); val z = g(2); if (z?.length == q?.length) return \"n\"; val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: a safe call of another"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); val b = a == 5 && q != null; val r = 1.let { q }; return \"$r $b\" }", "null false").SetArgDisplayNames("unproved: the right of an and"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); require(a == 1 || q != null); val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: a require of an or"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); val s = when (q) { \"x\" -> \"x\"; else -> \"${1.let { q }}\" }; return s }", "null").SetArgDisplayNames("unproved: a when of a constant"),
    new TestCaseData(Given + "fun require(b: Boolean) { }\nfun f(a: Int): String { val q = g(a); require(q != null); val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: the functions of the program win"),
    new TestCaseData(Given + "class D(val n: Int) { override fun toString(): String = \"d$n\" }\nfun h(x: D?): String { if (x == null) return \"n\"; return x.toString() }\nfun f(a: Int): String { return h(D(2)) }", "d2").SetArgDisplayNames("text: a proved object"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q == null) return \"n\"; return \"$q ${listOf(Pair(1, g(a)), Pair(2, g(3))).mapNotNull { (_, q) -> q }}\" }", "g2 [g3]").SetArgDisplayNames("unproved: a destructured name of a lambda"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q == null) return \"n\"; var s = \"$q\"; for ((n, q) in listOf(Pair(1, g(a)), Pair(2, g(3)))) { val r = n.let { q }; s += \" $r\" }; return s }", "g2 null g3").SetArgDisplayNames("unproved: a destructured name of a loop"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q == null) return \"n\"; val h = { q: String? -> 1.let { if (it > 0) q else null } }; return \"$q ${h(null)}\" }", "g2 null").SetArgDisplayNames("unproved: a parameter of a lambda"),
    new TestCaseData(Given + "fun s1(a: Int) { if (a == 1) throw IllegalStateException(\"x\") }\nfun f(a: Int): String { val q = g(a + 1); if (q == null) return \"n\"; val m: String? = try { s1(a); q } catch (q: IllegalStateException) { val r = 1.let { q.message }; r }; return \"$m\" }", "x").SetArgDisplayNames("unproved: a catch of the name"),
    new TestCaseData(Given + "fun gg(n: Int): String? = if (n > 1) \"g\" else null\nclass C { val x = 1.let { val q = gg(it); q } }\nfun f(a: Int): String { return \"${C().x}\" }", "null").SetArgDisplayNames("unproved: a field typed by a lambda"),
    new TestCaseData(Given + "val top = 1.let { val q = g(it); q }\nobject O { val x = 2.let { val q = g(it); q } }\nfun f(a: Int): String { return \"$top ${O.x}\" }", "null g2").SetArgDisplayNames("unproved: a property typed by a lambda"),
    new TestCaseData(Given + "object O { val s: String? = g(2); fun h(): String { if (s == null) return \"n\"; return listOf(1).map { s }.toString() } }\nfun f(a: Int): String { return O.h() }", "[g2]").SetArgDisplayNames("proved: a property of an object"),
    new TestCaseData(Given + "class D(val n: Int)\nfun h(x: D?): String = when (x) { is D -> listOf(1).map { x }.size.toString(); else -> \"n\" }\nfun f(a: Int): String { return h(D(2)) + h(null) }", "1n").SetArgDisplayNames("proved: when is"),
    new TestCaseData(Given + "class D(val n: Int)\nfun h(x: D?): String = when (x) { !is D -> \"n\"; else -> listOf(1).map { x }.size.toString() }\nfun f(a: Int): String { return h(D(2)) + h(null) }", "1n").SetArgDisplayNames("proved: when is not"),
    new TestCaseData(Given + "class D(val n: Int)\nfun h(x: D?): String { val y = x as D; return listOf(y.n).map { x }.size.toString() }\nfun f(a: Int): String { return h(D(2)) }", "1").SetArgDisplayNames("proved: a cast"),
    new TestCaseData(Given + "class D(val n: Int)\nfun h(x: D?): String { if (x !is D) return \"n\"; return listOf(1).map { x }.size.toString() }\nfun f(a: Int): String { return h(D(2)) + h(null) }", "1n").SetArgDisplayNames("proved: a test of a class"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); val n = q?.length ?: return \"n\"; return listOf(n).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: a safe call before an elvis"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); while (true) { if (q != null) break; return \"n\" }; return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: a boolean constant"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q: String? = null; if (a == 1) q = \"x\" else { q = if (a == 2) \"y\" else \"z\" }; val z = q; return listOf(1).map { z }.toString() }", "[x]").SetArgDisplayNames("proved: assigned by every branch"),
    new TestCaseData(Given + "fun s1(a: Int) { }\nfun f(a: Int): String { var q = g(a); try { q = \"t\" } finally { s1(a) }; val z = q; return listOf(1).map { z }.toString() }", "[t]").SetArgDisplayNames("proved: assigned in a try"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); require(q != null) { \"no $q\" }; return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: the message of require"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); requireNotNull(q) { \"no\" }; return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: the message of requireNotNull"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(a); q = \"a\".uppercase(); val z = q; return listOf(1).map { z }.toString() }", "[A]").SetArgDisplayNames("proved: assigned a text"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(a); q = when (a) { 1 -> \"o\"; else -> \"e\" }; val z = q; return listOf(1).map { z }.toString() }", "[o]").SetArgDisplayNames("proved: assigned when"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(a); q = \"x\" + a; val z = q; return listOf(1).map { z }.toString() }", "[x1]").SetArgDisplayNames("proved: assigned a text and a number"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = i(a); q = 5; val z = q; return listOf(1).map { z }.toString() }", "[5]").SetArgDisplayNames("proved: assigned a number"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q: Boolean? = null; if (a == 1) q = a == 1 && g(a) == null; val z = q; return \"${1.let { z }}\" }", "true").SetArgDisplayNames("proved: assigned a comparison"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q: Double? = null; q = 1.5; val z = q; return listOf(1).map { z }.toString() }", "[1.5]").SetArgDisplayNames("proved: assigned a fraction"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(a); q = g(2)!!; val z = q; return listOf(1).map { z }.toString() }", "[g2]").SetArgDisplayNames("proved: assigned an assertion"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(a); q = if (a == 2) return \"r\" else \"y\"; val z = q; return listOf(1).map { z }.toString() }", "[y]").SetArgDisplayNames("proved: assigned an if that returns"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(a); q = when (a) { 1 -> { \"b\" }; else -> throw IllegalStateException(\"x\") }; val z = q; return listOf(1).map { z }.toString() }", "[b]").SetArgDisplayNames("proved: assigned a when that throws"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(a); q = requireNotNull(g(2)); val z = q; return listOf(1).map { z }.toString() }", "[g2]").SetArgDisplayNames("proved: assigned requireNotNull"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(a); val t: String = \"t$a\"; q = t; val z = q; return listOf(1).map { z }.toString() }", "[t1]").SetArgDisplayNames("proved: assigned a typed variable"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(2); val t: String? = g(a); q = t; val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: assigned a nullable typed variable"),
    new TestCaseData(Given + "fun h(p: String, a: Int): String { var q = g(a); q = p; val z = q; return listOf(1).map { z }.toString() }\nfun f(a: Int): String { return h(\"p\", 1) }", "[p]").SetArgDisplayNames("proved: assigned a parameter"),
    new TestCaseData(Given + "fun h(p: String?, a: Int): String { var q = g(a + 1); q = p; val r = 1.let { q }; return \"$r\" }\nfun f(a: Int): String { return h(null, 1) }", "null").SetArgDisplayNames("unproved: assigned a parameter that may be null"),
    new TestCaseData(Given + "\nfun f(a: Int): String { fun l(n: Int): String? { return g(n) }; var q = g(2); q = l(a); val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: assigned a call of a local function"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(2); q = g(a); val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: assigned a call of a function that may give null"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(2); q = listOf(\"x\").firstOrNull { it == \"y\" }; val r = 1.let { q }; return \"$r\" }", "null").SetArgDisplayNames("unproved: assigned a member call"),
    new TestCaseData(Given + "class C { fun m(): String = \"m\"; fun h(a: Int): String { var q = g(a); q = m(); val z = q; return listOf(1).map { z }.toString() } }\nfun f(a: Int): String { return C().h(1) }", "[m]").SetArgDisplayNames("proved: assigned a method"),
    new TestCaseData(Given + "fun m(): String = \"f\"\nclass C { fun m(): String? = null; fun h(a: Int): String { var q = g(a); q = m(); val r = 1.let { q }; return \"$r\" } }\nfun f(a: Int): String { return C().h(1) }", "null").SetArgDisplayNames("unproved: assigned a method that may give null"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; val h = { k: Int -> k + 1 }; s += h(1); val r = 1.let { q }; return \"$r$s\" }", "g22").SetArgDisplayNames("proved: a function value between"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; fun h(k: Int): Int { return k + 1 }; s += h(1); val r = 1.let { q }; return \"$r$s\" }", "g22").SetArgDisplayNames("proved: a function between"),
    new TestCaseData(Given + "interface J { fun m(): Int }\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; val o = object : J { override fun m(): Int = 4 }; s += o.m(); val r = 1.let { q }; return \"$r$s\" }", "g24").SetArgDisplayNames("proved: an object between"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; if (a == 1) { val q = g(a); s += \"$q\" }; val r = 1.let { q }; return \"$r$s\" }", "g2null").SetArgDisplayNames("proved: shadowed in a block before"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; listOf(7).forEach { q -> s += q }; val r = 1.let { q }; return \"$r$s\" }", "g27").SetArgDisplayNames("proved: shadowed by a parameter of a lambda before"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; for (q in 1..2) s += q; val r = 1.let { q }; return \"$r$s\" }", "g212").SetArgDisplayNames("proved: shadowed by a loop before"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; for ((q, k) in listOf(Pair(1, 2))) s += q + k; val r = 1.let { q }; return \"$r$s\" }", "g23").SetArgDisplayNames("proved: shadowed by a destructuring loop before"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; when (val q = i(a + 1)) { null -> s += \"n\"; else -> s += q + 1 }; val r = 1.let { q }; return \"$r$s\" }", "g23").SetArgDisplayNames("proved: shadowed by a when before"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; var k = 0; do { val q = k; k++; s += q } while (q < 2); val r = 1.let { q }; return \"$r$s\" }", "g2012").SetArgDisplayNames("proved: shadowed by a do-while loop before"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; fun h(q: Int): Int { return q + 1 }; s += h(1); val r = 1.let { q }; return \"$r$s\" }", "g22").SetArgDisplayNames("proved: shadowed by a parameter of a function before"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return listOf(1, 2).map { k -> g(k).let { if (it == null) \"n\" else { val l = listOf(1, 2).map { it + 1 }; \"$l\" + 1.let { n -> it } } } }.toString() }", "[n, [2, 3]g2]").SetArgDisplayNames("proved: it"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; var k = 0; while (k < 3) { k++; if (q == null) continue; if (k == 2) continue; s += 1.let { q } }; return s }", "g2g2").SetArgDisplayNames("proved: a continue"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); var s = \"\"; var k = 0; while (k < 2) { k++; if (a == 1) continue; if (q == null) return \"n\" }; val r = 1.let { q }; return \"$r$s\" }", "null").SetArgDisplayNames("unproved: a continue before the proof"),
    new TestCaseData(Given + "class D(val s: String?)\nfun f(a: Int): String { var d = D(\"v\"); if (d.s == null) return \"n\"; d = D(null); val r = 1.let { d.s }; return \"$r\" }", "null").SetArgDisplayNames("unproved: an object of its own assigned"),
    new TestCaseData(Given + "class D(val s: String?)\nfun h(d: D?): String { if (d == null) return \"0\"; if (d.s == null) return \"1\"; return listOf(1).map { d.s }.toString() }\nfun f(a: Int): String { return h(D(\"v\")) + h(D(null)) + h(null) }", "[v]10").SetArgDisplayNames("proved: a property of a proved object"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); val r = q?.let { x -> listOf(1).map { q }.toString() + x }; return \"$r\" }", "[g2]g2").SetArgDisplayNames("proved: in the lambda of a safe call"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a); val k = q?.let { x -> x.length }; val r = 1.let { q }; return \"$r $k\" }", "null null").SetArgDisplayNames("unproved: after a safe call"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; val z = g(3); val y = g(4)!!.length; requireNotNull(z); if (z.isNullOrEmpty()) s += \"e\"; s += y; s += z ?: \"z\"; val r = 1.let { q }; return \"$r$s\" }", "g22g3").SetArgDisplayNames("proved: tests of others between"),
    new TestCaseData(Given + "class D(val n: Int)\nfun k(x: D?): String { val q = g(2); if (x !is D) return \"n\"; if (x is D && q != null) return 1.let { q }; return \"m\" }\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; s += k(D(1)); val r = 1.let { q }; return \"$r$s\" }", "g2g2").SetArgDisplayNames("proved: a test of the class of another between"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; val b = a == 1; if (b) s += \"b\"; if (!b || a == 3) s += \"c\"; val r = 1.let { q }; return \"$r$s\" }", "g2b").SetArgDisplayNames("proved: a flag between"),
    new TestCaseData(Given + "fun h(n: Int): Int = n\nfun f(a: Int): String { val q = g(a + 1); var s = \"\"; if (q == null) return \"n\"; s += h(n = 2); val r = 1.let { q }; return \"$r$s\" }", "g22").SetArgDisplayNames("proved: a named argument between"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q?.trim() != null) return listOf(1).map { q }.toString(); return \"n\" }", "[g2]").SetArgDisplayNames("proved: a safe call of it"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q?.trim()?.length == 2) return listOf(1).map { q }.toString(); return \"n\" }", "[g2]").SetArgDisplayNames("proved: a longer safe call of it"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (null == q) return \"n\"; return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: null first"),
    new TestCaseData(Given + "class D(val n: Int)\nfun h(q: D?): String { if (q === null) return \"n\"; return listOf(1).map { q }.size.toString() }\nfun f(a: Int): String { return h(D(1)) }", "1").SetArgDisplayNames("proved: the same object"),
    new TestCaseData(Given + "class C(s: String?) { val t = 1.let { s } }\nfun f(a: Int): String { return \"${C(null).t} ${C(\"v\").t}\" }", "null v").SetArgDisplayNames("unproved: a parameter of a constructor"),
    new TestCaseData(Given + "class C(s: String?) { val t: String = if (s == null) \"n\" else listOf(1).map { s }.toString() }\nfun f(a: Int): String { return \"${C(null).t} ${C(\"v\").t}\" }", "n [v]").SetArgDisplayNames("proved: a parameter of a constructor"),
    new TestCaseData(Given + "typealias T = String?\nfun h(q: T): String = \"${1.let { q }}\"\nfun f(a: Int): String { return h(null) + h(\"x\") }", "nullx").SetArgDisplayNames("unproved: an alias of a nullable type"),
    new TestCaseData(Given + "open class B(val s: String?)\nobject O : B(g(1)) { fun h(): String = \"${1.let { s }}\" }\nfun f(a: Int): String { return O.h() }", "null").SetArgDisplayNames("unproved: an object with a superclass"),
    new TestCaseData(Given + "\nfun f(a: Int): String { return \"${listOf(1, 2, 7).mapNotNull { if (it < 5) return@mapNotNull if (it == 1) g(it) else \"b\"; \"z\" }}\" }", "[b, z]").SetArgDisplayNames("branch: a labelled return of an if"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(2); val h = { val t = q; if (t == null) \"n\" else \"v\" }; if (q == null) return \"x\"; val r = h(); q = g(a); return r + h() }", "vn").SetArgDisplayNames("proved: it took a lambda that runs later"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q = g(2); if (q == null) return \"x\"; val h = { 1.let { if (it > 0) q else null } }; q = g(a); return \"${h()}\" }", "null").SetArgDisplayNames("unproved: a later lambda sees the assigned"),
    new TestCaseData(Given + "class D(val s: String?)\nclass C(val s: String?) { fun h(): String { if (s == null) return \"n\"; return \"${D(null).run { 1.let { s } }}\" } }\nfun f(a: Int): String { return C(\"v\").h() }", "null").SetArgDisplayNames("unproved: a property in a lambda with a receiver"),
    new TestCaseData(Given + "fun m(n: Int): String? = g(n - 2)\nfun m() = 1.let { var q = g(2); q = m(it); q }\nfun f(a: Int): String { return \"${m()} ${m(3)}\" }", "null null").SetArgDisplayNames("unproved: an overload whose type is being inferred"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q: Char? = null; q = 'c'; val r = 1.let { q }; return \"$r\" }", "c").SetArgDisplayNames("proved: a character"),
    new TestCaseData(Given + "class D(val n: Int)\nfun h(q: D?): String { if (q is D) return listOf(1).map { q }.size.toString(); return \"n\" }\nfun f(a: Int): String { return h(D(2)) + h(null) }", "1n").SetArgDisplayNames("proved: is of a class"),
    new TestCaseData(Given + "\nfun f(a: Int): String { val q = g(a + 1); if (q == null || false) return \"n\"; return listOf(1).map { q }.toString() }", "[g2]").SetArgDisplayNames("proved: or false"),
    new TestCaseData(Given + "\nfun f(a: Int): String { var q: Boolean? = null; var s = \"\"; q = a == 1 || a == 2; s += 1.let { if (it > 0) q else null }; q = a != 1; s += 1.let { if (it > 0) q else null }; q = a == 1; s += 1.let { if (it > 0) q else null }; return s }", "truefalsetrue").SetArgDisplayNames("proved: assigned conditions"),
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

  [TestCase(Given + "fun f(a: Int): String = \"${listOf(a).map { val q = g(it); q }}\"", "of nullable elements is outside the imported subset")]
  [TestCase("fun h(x: Set<Int>?): String = x.toString()\nfun f(a: Int): String = h(null)", "a nullable Set<Int> is outside the imported subset")]
  public void OutsideTheSubset_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }
}
