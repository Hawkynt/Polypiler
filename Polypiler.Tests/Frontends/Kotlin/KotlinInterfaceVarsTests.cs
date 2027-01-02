using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>A <c>var</c> of an interface, and a <c>var</c> that overrides a property (#5006). The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinInterfaceVarsTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("var: read and written through the interface", "interface I { var x: Int }\nclass C : I { override var x: Int = 3 }\nfun f(a: Int): String { val i: I = C(); i.x = a; i.x += 4; i.x++; val o = i.x--; return \"$o ${i.x}\" }", [(1, "6 5"), (2, "7 6")]),
    ("var: of the constructor", "interface I { var x: Int }\nclass C(override var x: Int) : I\nfun f(a: Int): String { val c = C(a); val i: I = c; i.x *= 5; c.x += 1; return \"${i.x} ${c.x}\" }", [(1, "6 6"), (2, "11 11")]),
    ("var: of a data class", "interface I { var x: Int }\ndata class C(override var x: Int, val s: String) : I\nfun f(a: Int): String { val c = C(a, \"q\"); val i: I = c; i.x = i.x + 7; val d = c.copy(x = 1); return \"$c $d ${c == d} ${c == C(a + 7, \"q\")}\" }", [(1, "C(x=8, s=q) C(x=1, s=q) false true"), (2, "C(x=9, s=q) C(x=1, s=q) false true")]),
    ("var: computed", "interface I { var x: Int }\nclass C : I { var log = \"\"; private var n = 1; override var x: Int\n  get() { log += \"g\"; return n * 2 }\n  set(v) { log += \"s$v\"; n = v } }\nfun f(a: Int): String { val c = C(); val i: I = c; i.x = a; i.x += 3; return \"${i.x} ${c.log}\" }", [(1, "10 s1gs5g"), (2, "14 s2gs7g")]),
    ("var: two implementers", "interface I { var x: Int }\nclass C : I { override var x: Int = 3 }\nclass D : I { private val l = mutableListOf<Int>(); override var x: Int\n  get() = l.size\n  set(v) { l.add(v) } }\nfun f(a: Int): String { val l = listOf<I>(C(), D(), C()); for (i in l) { i.x = a + 5; i.x = a } ; return l.map { it.x }.joinToString() }", [(1, "1, 2, 1"), (2, "2, 2, 2")]),
    ("var: a function that takes the interface", "interface I { var x: Int }\nclass C(override var x: Int) : I\nfun I.bump(n: Int) { x += n }\nfun twice(i: I) { i.x = i.x * 2 }\nfun f(a: Int): String { val c = C(a); c.bump(3); twice(c); return \"${c.x}\" }", [(1, "8"), (2, "10")]),
    ("var: of an object", "interface I { var x: Int }\nobject O : I { override var x: Int = 3 }\nfun f(a: Int): String { O.x = a; val i: I = O; i.x += 2; return \"${O.x} ${i.x}\" }", [(1, "3 3"), (2, "4 4")]),
    ("var: of an object expression", "interface I { var x: Int }\nfun f(a: Int): String { var k = 0; val i = object : I { override var x: Int = a }; val j: I = i; j.x += 2; k += j.x; return \"$k ${i.x}\" }", [(1, "3 3"), (2, "4 4")]),
    ("var: of a local class", "interface I { var x: Int }\nfun f(a: Int): String { class C(override var x: Int) : I\n  val i: I = C(a); i.x -= 4; return \"${i.x}\" }", [(1, "-3"), (2, "-2")]),
    ("var: inherited from an open base", "interface I { var x: Int }\nopen class B : I { override var x: Int = 2 }\nclass C : B() { fun up() { x += 5 } }\nfun f(a: Int): String { val c = C(); c.up(); val i: I = c; i.x += a; val b: B = c; b.x += 1; return \"${c.x}\" }", [(1, "9"), (2, "10")]),
    ("var: an interface that extends it", "interface I { var x: Int }\ninterface J : I { val y: Int }\nclass C(override var x: Int) : J { override val y: Int get() = x + 1 }\nfun f(a: Int): String { val j: J = C(a); j.x = 8 * a; return \"${j.x} ${j.y}\" }", [(1, "8 9"), (2, "16 17")]),
    ("var: of two interfaces", "interface I { var x: Int }\ninterface J { var x: Int }\nclass C : I, J { override var x: Int = 1 }\nfun f(a: Int): String { val c = C(); val i: I = c; val j: J = c; i.x = a; j.x += 10; return \"${i.x} ${j.x}\" }", [(1, "11 11"), (2, "12 12")]),
    ("var: a var of one and a val of the other", "interface I { var x: Int }\ninterface J { val x: Int }\nclass C : I, J { override var x: Int = 1 }\nfun f(a: Int): String { val c = C(); val i: I = c; val j: J = c; i.x = a; return \"${j.x}\" }", [(1, "1"), (2, "2")]),
    ("var: assigned in init", "interface I { var x: Int }\nclass C(a: Int) : I { override var x: Int\n  init { x = a * 2; x += 1 } }\nfun f(a: Int): String { val i: I = C(a); i.x += 1; return \"${i.x}\" }", [(1, "4"), (2, "6")]),
    ("var: String?", "interface I { var s: String? }\nclass C : I { override var s: String? = null }\nfun f(a: Int): String { val i: I = C(); val o = i.s; if (a > 1) i.s = \"q$a\"; return \"$o ${i.s ?: \"-\"} ${i.s?.length}\" }", [(1, "null - null"), (2, "null q2 2")]),
    ("var: Char", "interface I { var c: Char }\nclass C : I { override var c: Char = 'a' }\nfun f(a: Int): String { val i: I = C(); i.c = i.c + a; i.c++; return \"${i.c}\" + i.c + C().c }", [(1, "cca"), (2, "dda")]),
    ("var: Float, Long, Boolean", "interface I { var v: Float; var l: Long; var b: Boolean }\nclass C : I { override var v: Float = 1f; override var l: Long = 2; override var b: Boolean = false }\nfun f(a: Int): String { val i: I = C(); i.v += a; i.v /= 2f; i.l += a; i.l *= 3_000_000_000; i.b = !i.b; return \"${i.v} ${i.l} ${i.b}\" }", [(1, "1.0 9000000000 true"), (2, "1.5 12000000000 true")]),
    ("var: a list", "interface I { var l: List<Int> }\nclass C : I { override var l: List<Int> = emptyList() }\nfun f(a: Int): String { val i: I = C(); i.l = i.l + a; i.l += 4; return \"${i.l}\" }", [(1, "[1, 4]"), (2, "[2, 4]")]),
    ("var: a mutable list", "interface I { var l: MutableList<Int> }\nclass C : I { override var l: MutableList<Int> = mutableListOf(1) }\nfun f(a: Int): String { val i: I = C(); i.l.add(a); i.l = mutableListOf(a, a); i.l.add(3); return \"${i.l}\" }", [(1, "[1, 1, 3]"), (2, "[2, 2, 3]")]),
    ("var: an array", "interface I { var t: IntArray }\nclass C : I { override var t: IntArray = IntArray(2) }\nfun f(a: Int): String { val i: I = C(); i.t[1] = a; i.t[1] += 2; val o = i.t; i.t = intArrayOf(a, 9); o[0] = 7; return \"${o.toList()} ${i.t.toList()}\" }", [(1, "[7, 3] [1, 9]"), (2, "[7, 4] [2, 9]")]),
    ("var: a nullable function value", "interface I { var on: ((Int) -> Int)? }\nclass C : I { override var on: ((Int) -> Int)? = null }\nfun f(a: Int): String { val i: I = C(); val o = i.on?.invoke(a); i.on = { it * 10 }; return \"$o ${i.on?.invoke(a)}\" }", [(1, "null 10"), (2, "null 20")]),
    ("var: the order of its operands", "interface I { var x: Int }\nvar l = \"\"\nclass C : I { override var x: Int = 1 }\nfun c(i: I): I { l += \"r\"; return i }\nfun v(a: Int): Int { l += \"v\"; return a }\nfun f(a: Int): String { l = \"\"; val i: I = C(); c(i).x = v(a); c(i).x += v(3); c(i).x++; return \"$l ${i.x}\" }", [(1, "rvrvr 5"), (2, "rvrvr 6")]),
    ("var: the setter of a nested class", "class H { interface I { var x: Int }\n  class M : I { @Volatile override var x: Int = 0 } }\nfun f(a: Int): String { val m = H.M(); m.x = a; val i: H.I = m; i.x += 1; return \"${m.x}\" }", [(1, "2"), (2, "3")]),
    ("var: apply and with", "interface I { var x: Int }\nclass C : I { override var x: Int = 1 }\nfun f(a: Int): String { val i: I = C().apply { x = a }; with(i) { x += 2; this.x *= 2 }; i.run { x-- }; i.also { it.x += 100 }; return \"${i.x}\" }", [(1, "105"), (2, "107")]),
    ("var: sealed interface", "sealed interface S { var n: Int }\nclass A(override var n: Int) : S\nclass B(override var n: Int) : S\nfun g(s: S): Int = when (s) { is A -> { s.n += 1; s.n } is B -> s.n * 2 }\nfun f(a: Int): String { val s: S = if (a > 1) A(a) else B(a); s.n += 4; return \"${g(s)} ${s.n}\" }", [(1, "10 5"), (2, "7 7")]),
    ("over a val: a var with a setter", "interface R { val x: Int }\nclass M : R { override var x: Int = 0 }\nfun f(a: Int): String { val m = M(); val r: R = m; val o = r.x; m.x = a; m.x += 3; return \"$o ${r.x}\" }", [(1, "0 4"), (2, "0 5")]),
    ("over a val: a volatile var", "interface T { val d: Float; val n: Boolean\n  class Mutable : T { @Volatile override var d: Float = 0f\n    @Volatile override var n: Boolean = false } }\nfun f(a: Int): String { val m = T.Mutable(); val t: T = m; m.d = a + 0.5f; m.n = a > 1; return \"${t.d} ${t.n}\" }", [(1, "1.5 false"), (2, "2.5 true")]),
    ("over a val: a private setter", "interface R { val x: Int }\nclass M : R { override var x = 0\n    private set\n  fun to(n: Int) { x = n; x += 1; this.x++ } }\nfun f(a: Int): String { val m = M(); val r: R = m; m.to(a); return \"${r.x} ${m.x}\" }", [(1, "3 3"), (2, "4 4")]),
    ("over a val: of the constructor", "interface R { val x: Int }\nclass M(override var x: Int) : R\nfun f(a: Int): String { val m = M(a); m.x++; val r: R = m; return \"${r.x}\" }", [(1, "2"), (2, "3")]),
    ("over a val: computed", "interface R { val x: Int }\nclass M : R { private var k = 4; override var x: Int\n  get() = k + 1\n  set(v) { k = v } }\nfun f(a: Int): String { val m = M(); m.x = a; val r: R = m; return \"${r.x}\" }", [(1, "2"), (2, "3")]),
    ("over a val: an object", "interface R { val x: Int }\nobject O : R { override var x: Int = 1\n    private set\n  fun up(n: Int) { x = n } }\nfun f(a: Int): String { O.up(a); val r: R = O; return \"${r.x} ${O.x}\" }", [(1, "1 1"), (2, "2 2")]),
    ("over a val: an open class", "interface R { val x: Int }\nopen class B : R { override var x: Int = 1 }\nclass C : B() { fun up() { x += 2 } }\nfun f(a: Int): String { val c = C(); c.up(); c.x += a; val b: B = c; val r: R = c; return \"${b.x} ${r.x}\" }", [(1, "4 4"), (2, "5 5")]),
    ("over a val: with a default", "interface R { val x: Int get() = 5 }\nclass M : R { override var x: Int = 1 }\nclass N : R\nfun f(a: Int): String { val m = M(); m.x += a; val l = listOf<R>(m, N()); return l.map { it.x }.toString() }", [(1, "[2, 5]"), (2, "[3, 5]")]),
    ("default: accessors", "interface I { var s: String?\n    get() = null\n    set(_) {}\n  val n: Int }\nclass C : I { override val n: Int = 4 }\nclass D : I { override val n: Int = 5; override var s: String? = \"d\" }\nfun f(a: Int): String { val l = listOf<I>(C(), D()); for (i in l) i.s = \"v$a\"; return l.map { \"${it.s}${it.n}\" }.toString() }", [(1, "[null4, v15]"), (2, "[null4, v25]")]),
    ("default: accessors that use the others", "interface I { var n: Int; var twice: Int\n    get() = n * 2\n    set(v) { n = v / 2 } }\nopen class C(override var n: Int) : I\nclass D : C(1) { override var n: Int = 100 }\nfun f(a: Int): String { val c = C(a); c.twice += 6; val d: I = D(); d.twice = a * 8; d.twice += 2; return \"${c.n} ${c.twice} ${d.n} ${d.twice}\" }", [(1, "4 8 5 10"), (2, "5 10 9 18")]),
    ("default: one of a base interface", "interface I { var n: Int\n    get() = 3\n    set(v) { log += v } }\nvar log = 0\ninterface J : I\nclass C : J\nfun f(a: Int): String { log = 0; val c = C(); c.n = a; c.n += 1; val i: I = c; i.n = 1; return \"$log ${i.n}\" }", [(1, "6 3"), (2, "7 3")]),
    ("default: super calls them", "interface I { var n: Int\n    get() = 3\n    set(v) { log += v } }\nvar log = 0\nclass C : I { override var n: Int\n  get() = super.n + 1\n  set(v) { super.n = v * 10 } }\nfun f(a: Int): String { log = 0; val i: I = C(); i.n = a; i.n += 1; return \"$log ${i.n}\" }", [(1, "60 4"), (2, "70 4")]),
    ("default: an object", "interface I { var s: String?\n    get() = null\n    set(_) {}\n  val n: Int }\nobject O : I { override val n: Int = 1 }\nfun f(a: Int): String { O.s = \"x\"; val i: I = O; i.s = \"y$a\"; return \"${O.s} ${i.s}\" }", [(1, "null null"), (2, "null null")]),
    ("step: as a value", "interface I { var x: Int }\nclass C(override var x: Int) : I\nfun f(a: Int): String { val i: I = C(a); val o = i.x++; val p = ++i.x; val q = i.x--; val r = --i.x; return \"$o $p $q $r ${i.x}\" }", [(1, "1 3 3 1 1"), (2, "2 4 4 2 2")]),
    ("step: the accessors it calls", "interface I { var x: Int }\nvar l = \"\"\nclass C : I { private var k = 5; override var x: Int\n  get() { l += \"g\"; return k }\n  set(v) { l += \"s\"; k = v * 2 } }\nfun f(a: Int): String { l = \"\"; val i: I = C(); val o = i.x++; l += \" \"; val p = ++i.x; return \"$o $p $l\" }", [(1, "5 26 gs gsg"), (2, "5 26 gs gsg")]),
    ("step: inside the class", "interface I { var x: Int }\nopen class C : I { override var x: Int = 1; fun next(): Int = x++; fun pre(): Int = ++x; fun own(): Int = this.x-- }\nfun f(a: Int): String { val c = C(); c.x = a; return \"${c.next()} ${c.pre()} ${c.own()} ${c.x}\" }", [(1, "1 3 3 2"), (2, "2 4 4 3")]),
    ("step: a computed var", "class C { var n = 1; var x: Int\n  get() = n * 2\n  set(v) { n = v } }\nfun f(a: Int): String { val c = C(); val o = c.x++; val p = ++c.x; return \"$o $p ${c.n}\" }", [(1, "2 14 7")]),
    ("step: a Char", "interface I { var c: Char }\nclass C : I { override var c: Char = 'a' }\nfun f(a: Int): String { val i: I = C(); i.c = i.c + a; val o = i.c++; val p = ++i.c; return \"$o$p${i.c}\" + o + p }", [(1, "bddbd"), (2, "ceece")]),
    ("step: Long and Double", "interface I { var l: Long; var d: Double }\nclass C : I { override var l = 5L; override var d = 0.5 }\nfun f(a: Int): String { val i: I = C(); val o = i.l++ + a; val p = --i.d; return \"$o $p ${i.l} ${i.d--}\" }", [(1, "6 -0.5 6 -0.5"), (2, "7 -0.5 6 -0.5")]),
    ("step: by name in a receiver", "interface I { var x: Int }\nclass C(override var x: Int) : I\nfun I.next(): Int = x++\nfun f(a: Int): String { val i: I = C(a); val o = i.next(); val p = with(i) { ++x }; return \"$o $p\" }", [(1, "1 3"), (2, "2 4")]),
    ("var: a setter that ignores its value", "interface I { var x: Int }\nclass C : I { override var x: Int\n  get() = 3\n  set(_) { } }\nfun f(a: Int): String { val i: I = C(); i.x = a; i.x += 1; return \"${i.x}\" }", [(1, "3"), (2, "3")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void APropertyBehindAnInterface_IsWrittenAsKotlinDoes(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  [TestCase("interface I { var x: Int }\nclass C : I { override val x: Int = 1 }", "the property 'x' of 'C' overrides a var")]
  [TestCase("interface I { var x: Int }\nclass C : I { override val x: Int get() = 1 }", "the property 'x' of 'C' overrides a var")]
  [TestCase("interface I { var x: Int }\nclass C : I { override var x: Int = 1\n  private set }", "the property 'x' of 'C' overrides a var")]
  [TestCase("interface I { var x: Int\n  get() = 1 }", "the var 'x' of an interface with a body for one accessor")]
  [TestCase("interface I { var x: Int\n  set(v) { } }", "the var 'x' of an interface with a body for one accessor")]
  [TestCase("class C { override var x: Int = 1 }", "the property 'x' overrides no property")]
  [TestCase("class C { override var x: Int\n  get() = 1\n  set(v) { } }", "the property 'x' overrides no property")]
  [TestCase("interface I { var x: Int }\nclass C : I", "the class 'C' does not implement 'x' of 'I'")]
  [TestCase("interface I { var x: Int }\nfun f(i: I): String = \"${i.y++}\"", "step of anything but")]
  [TestCase("interface I { var s: String }\nfun f(i: I): String = \"${i.s++}\"", "step of anything but")]
  public void WhatTheSubsetLacks_IsRefusedByName(string source, string message)
    => Assert.That(() => KotlinOutcomes.Import(source), Throws.InvalidOperationException.With.Message.Contains(message));

}
