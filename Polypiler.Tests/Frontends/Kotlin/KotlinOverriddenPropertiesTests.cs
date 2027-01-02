using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>A property that an open class and a class below it override, and <c>super</c> of a property (#5006). The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinOverriddenPropertiesTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("over again: a val of an open class", "interface R { val x: Int }\nopen class B : R { override val x: Int = 1 }\nclass C(override val x: Int) : B()\nfun f(a: Int): String { val b: B = C(a + 5); val r: R = b; return \"${b.x} ${r.x}\" }", [(1, "6 6"), (2, "7 7")]),
    ("over again: a var of an open class", "interface I { var x: Int }\nopen class B : I { override var x: Int = 1; fun own() = x }\nclass C : B() { override var x: Int = 50 }\nfun f(a: Int): String { val b: B = C(); b.x += a; val i: I = b; i.x += 1; return \"${b.x} ${i.x} ${b.own()}\" }", [(1, "52 52 52"), (2, "53 53 53")]),
    ("over again: computed above an open class", "interface I { var x: Int }\nopen class B : I { override var x: Int = 1 }\nclass C : B() { var log = \"\"; override var x: Int\n  get() = 7\n  set(v) { log += \"s$v\" } }\nfun f(a: Int): String { val c = C(); val b: B = c; b.x = a; val i: I = b; i.x += 1; return \"${b.x} ${c.log}\" }", [(1, "7 s1s8"), (2, "7 s2s8")]),
    ("over again: super reads the base", "interface I { var x: Int }\nopen class B : I { override var x: Int = 1 }\nclass C : B() { override var x: Int\n  get() = super.x * 2\n  set(v) { super.x = v + 1 } }\nfun f(a: Int): String { val b: B = C(); b.x = a; return \"${b.x}\" }", [(1, "4"), (2, "6")]),
    ("open: super of a val", "interface R { val x: Int }\nopen class B(override val x: Int) : R\nopen class C(n: Int) : B(n) { override val x: Int get() = super.x + 10 }\nclass D(n: Int) : C(n) { override val x: Int = 7; fun up() = super.x }\nfun f(a: Int): String { val d = D(a); val b: B = d; val r: R = C(a); return \"${d.x} ${d.up()} ${b.x} ${r.x}\" }", [(1, "7 11 7 11"), (2, "7 12 7 12")]),
    ("open: a Char", "interface R { val c: Char }\nopen class B : R { override val c: Char = 'b'; fun t() = \"\" + c + c }\nclass C(override val c: Char) : B()\nfun f(a: Int): String { val b: B = C('x' + a); return b.t() + b.c + B().t() }", [(1, "yyybb"), (2, "zzzbb")]),
    ("open: three deep", "interface I { var x: Int }\nopen class A : I { override var x: Int = 1 }\nopen class B : A() { override var x: Int = 10 }\nclass C : B() { override var x: Int = 100; fun below() = super.x }\nfun f(a: Int): String { val c = C(); val i: A = c; i.x += a; return \"${i.x} ${c.below()} ${B().x} ${(c as I).x}\" }", [(1, "101 10 10 101"), (2, "102 10 10 102")]),
    ("made: read and written while it is made", "interface R { val x: Int }\nopen class B(n: Int) : R { override var x: Int = n; val made = x + 1; init { x = x * 2; x += 1 } }\nclass C(n: Int) : B(n) { init { x += 5 } }\nfun f(a: Int): String { val c = C(a); return \"${c.x} ${c.made} ${B(a).x}\" }", [(1, "8 2 3"), (2, "10 3 5")]),
    ("super: a property that overrides none", "open class B { var n = 1 }\nclass C : B() { fun s(v: Int) { super.n = v; super.n += 2 } }\nfun f(a: Int): String { val c = C(); c.s(a); return \"${c.n}\" }", [(1, "3"), (2, "4")]),
    ("super: a compound of accessors", "interface I { var x: Int }\nopen class B : I { override var x: Int = 1 }\nclass C : B() { override var x: Int = 7; fun s(v: Int) { super.x += v } ; fun b() = super.x }\nfun f(a: Int): String { val c = C(); c.s(a); return \"${c.x} ${c.b()}\" }", [(1, "7 2"), (2, "7 3")]),
    ("super: accessors without a field", "interface I { var x: Int }\nvar l = \"\"\nopen class B : I { private var k = 1; override var x: Int\n  get() = k\n  set(v) { l += \"B$v\"; k = v } }\nclass C : B() { override var x: Int\n  get() = super.x + 1\n  set(v) { super.x = v * 2 } }\nfun f(a: Int): String { l = \"\"; val b: B = C(); b.x = a; b.x += 1; return \"${b.x} $l\" }", [(1, "9 B2B8"), (2, "13 B4B12")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void TheNearestProperty_IsRead(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  [TestCase("interface R { val x: Int }\nopen class B : R { override val x: Int = 1; val made = x }\nclass C : B() { override val x: Int = 2 }", "the property 'x', which a class below 'B' overrides")]
  [TestCase("interface I { var x: Int }\nopen class B : I { override var x: Int = 1; init { x = 2 } }\nclass C : B() { override var x: Int = 2 }", "the property 'x', which a class below 'B' overrides")]
  [TestCase("open class B { var n = 1 }\nclass C : B() { fun s() { super.m = 1 } }", "'B' has no property 'm'")]
  [TestCase("interface I { var x: Int }\nabstract class B : I\nclass C : B() { override var x: Int\n  get() = 1\n  set(v) { super.x = v } }", "the abstract 'x' has no body for super to call")]
  public void WhatTheSubsetLacks_IsRefusedByName(string source, string message)
    => Assert.That(() => KotlinOutcomes.Import(source), Throws.InvalidOperationException.With.Message.Contains(message));

}
