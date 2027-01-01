using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Local functions that share a variable with a closure (#4869): one that gives back, stores or runs a lambda that uses a
/// variable of the function around is a closure itself, so that every write reaches the one variable. The outcomes are those
/// of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinSharedVariablesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  /// <summary>The snippets, each a function <c>f</c> of one Int, with what kotlinc's program gives for each argument.</summary>
  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("issue", "fun f(a: Int): String { var s = \"\"; fun pick(): (Int) -> Boolean { s += \"p\"; return { s += it; it >= a } }\n  val p = pick(); val r = p(1); return \"$r $s\" }", [(1, "true p1"), (2, "false p1")]),
    ("returned, only lambda writes", "fun f(a: Int): String { var n = a; fun inc(): () -> Int = { n += 1; n }\n  val i = inc(); i(); i(); return \"$n\" }", [(1, "3"), (5, "7")]),
    ("returned lambda reads, later write", "fun f(a: Int): String { var n = a; fun get(): () -> Int = { n }\n  val g = get(); n = 9; return \"${g()}\" }", [(1, "9")]),
    ("kept in list", "fun f(a: Int): String { var n = 0; val xs: MutableList<(Int) -> Unit> = mutableListOf(); fun reg(k: Int) { xs.add({ n += it * k }) }\n  reg(1); reg(10); for (x in xs) x(a); return \"$n\" }", [(1, "11"), (3, "33")]),
    ("kept in property", "class Bus4 { var h: (Int) -> Unit = { } }\nfun f(a: Int): String { var s = \"-\"; val b = Bus4(); fun hook() { b.h = { s += it } }\n  hook(); val q = b.h; q(a); q(2); return s }", [(1, "-12")]),
    ("called before the return", "fun f(a: Int): String { var n = a; fun g(): Int { val add = { x: Int -> n += x }; add(2); add(3); return n }\n  return \"${g()} $n\" }", [(1, "6 6")]),
    ("only read, val", "fun f(a: Int): String { val n = a * 2; fun g(): (Int) -> Int = { it + n }\n  return \"${g()(3)}\" }", [(1, "5")]),
    ("outer lambda written, called inside", "fun f(a: Int): String { var n = a; val inc = { n += 1 }; fun g() { inc(); n += 10 }\n  g(); return \"$n\" }", [(1, "12")]),
    ("outer lambda written, read after call", "fun f(a: Int): String { var n = a; val inc = { n += 1 }; fun g(): Int { inc(); return n }\n  return \"${g()} ${g()} $n\" }", [(1, "2 3 3")]),
    ("outer lambda as an argument", "fun f(a: Int): String { var n = a; fun g(h: () -> Unit): Int { h(); n += 10; h(); return n }\n  return \"${g { n += 1 }} $n\" }", [(1, "13 13")]),
    ("recursive", "fun f(a: Int): String { var n = 0; fun go(k: Int) { if (k == 0) return; n += k; go(k - 1) }\n  go(a); return \"$n\" }", [(1, "1"), (4, "10")]),
    ("recursive, inlined lambda", "fun f(a: Int): String { var n = 0; fun go(k: Int) { if (k == 0) return; listOf(1, 2).forEach { n += it * k }; go(k - 1) }\n  go(a); return \"$n\" }", [(1, "3"), (4, "30")]),
    ("through another", "fun f(a: Int): String { var n = a; fun inc() { n += 1 }\n  fun pick(): () -> Unit = { inc() }\n  val i = pick(); i(); i(); return \"$n\" }", [(1, "3")]),
    ("reference", "fun f(a: Int): String { var n = a; fun inc() { n += 1 }\n  val i = ::inc; fun g() { i(); n += 10 }\n  g(); i(); return \"$n\" }", [(1, "13")]),
    ("reference returned", "fun f(a: Int): String { var n = a; fun inc() { n += 1 }\n  fun pick(): () -> Unit = ::inc\n  val i = pick(); i(); i(); return \"$n\" }", [(1, "3")]),
    ("calls a value function", "fun f(a: Int): String { var s = \"\"; fun pick(t: String): () -> Unit { s += \"<\"; return { s += t } }\n  fun two() { val x = pick(\"x\"); s += \"-\"; x(); pick(\"y\")() }\n  two(); s += a; two(); return s }", [(1, "<-x<y1<-x<y")]),
    ("nested", "fun f(a: Int): String { var n = a; fun out(): () -> Int { var m = 10; fun inn(): () -> Int = { m += 1; n += 1; m * 100 + n }\n    return inn() }\n  val i = out(); i(); return \"${i()} $n\" }", [(1, "1203 3")]),
    ("own variable", "fun f(a: Int): String { fun counter(): () -> Int { var c = a; return { c += 1; c } }\n  val x = counter(); val y = counter(); x(); x(); return \"${x()} ${y()}\" }", [(1, "4 2")]),
    ("throws", "fun f(a: Int): String { var s = \"\"; fun g(): () -> Int { s += \"g\"; return { s += \"l\"; if (a > 0) throw IllegalStateException(\"x\"); 1 } }\n  try { g()() } catch (e: IllegalStateException) { s += \"c\" }\n  return s }", [(0, "gl"), (1, "glc")]),
    ("early return, if", "fun f(a: Int): String { var s = \"\"; fun g(k: Int): (() -> Unit)? { if (k < 0) return null; s += k; return { s += \"!\" } }\n  g(a)?.invoke(); g(-1)?.invoke(); return s }", [(1, "1!")]),
    ("loop variable", "fun f(a: Int): String { var n = 0; val xs: MutableList<() -> Unit> = mutableListOf(); for (i in 1..3) { fun add() { xs.add({ n += i * a }) }\n    add() }\n  for (x in xs) x(); return \"$n\" }", [(1, "6"), (2, "12")]),
    ("defaults, no parameter read", "fun f(a: Int): String { var n = a; fun g(k: Int = 2, m: Int = 5): () -> Unit = { n += k * m }\n  g()(); g(3)(); g(m = 1)(); return \"$n\" }", [(1, "28")]),
    ("passed to a function", "fun twice28(h: () -> Unit) { h(); h() }\nfun f(a: Int): String { var n = a; fun g() { twice28 { n += 1 }; n *= 2 }\n  g(); return \"$n\" }", [(1, "6")]),
    ("passed, returns value", "fun ap29(h: (Int) -> Int): Int = h(5)\nfun f(a: Int): String { var n = a; fun g(): Int = ap29 { n += it; n }\n  return \"${g()} ${g()} $n\" }", [(1, "6 11 11")]),
    ("shadowed by parameter", "fun f(a: Int): String { var n = a; fun g(n: Int): () -> Int = { n + 1 }\n  n += 1; return \"${g(5)()} $n\" }", [(1, "6 2")]),
    ("shadowed in lambda", "fun f(a: Int): String { var n = a; val k = { n: Int -> n + 1 }; fun g(d: Int) { if (d > 0) { n += k(d); g(d - 1) } }\n  g(3); return \"$n\" }", [(1, "10")]),
    ("in object", "object Box32 { fun f(a: Int): String { var s = \"\"; fun pick(): (Int) -> Unit { s += \"p\"; return { s += it } }\n  pick()(a); return s } }\nfun f(a: Int): String = Box32.f(a)", [(1, "p1")]),
    ("in class", "class Cls33 { fun f(a: Int): String { var s = \"\"; fun pick(): (Int) -> Unit { s += \"p\"; return { s += it } }\n  pick()(a); return s } }\nfun f(a: Int): String = Cls33().f(a)", [(1, "p1")]),
    ("step operators", "fun f(a: Int): String { var n = a; fun g(): () -> Int = { n++ }\n  fun h(): () -> Int = { --n }\n  val x = g(); val y = h(); return \"${x()}${x()}${y()} $n\" }", [(1, "122 2")]),
    ("nullable and string", "fun f(a: Int): String { var t: String? = null; fun g(): (String) -> Unit = { t = it }\n  val x = g(); val b = t; x(\"v$a\"); return \"$b $t\" }", [(1, "null v1")]),
    ("two vars, one shared", "fun f(a: Int): String { var n = a; var m = 0; fun g(): () -> Unit { m += 1; return { n += m } }\n  g()(); m += 5; g()(); return \"$n $m\" }", [(1, "9 7")]),
    ("deferred assignment", "fun f(a: Int): String { var n: Int; n = a; fun g(): () -> Int = { n }\n  val x = g(); n += 4; return \"${x()}\" }", [(1, "5")]),
    ("value function before another by ref", "fun f(a: Int): String { var s = \"\"; val log = { t: String -> s += t }; fun g(k: Int) { log(\"g$k\"); if (k > 0) s += \".\" }\n  fun h() { g(1); s += \"h\"; log(\"!\") }\n  h(); return s }", [(1, "g1.h!")]),
    ("called in lambda of outer", "fun f(a: Int): String { var n = a; fun inc() { n += 1 }\n  val l = { inc(); n += 10 }; l(); l(); return \"$n\" }", [(1, "23")]),
    ("inlined lambda in outer", "fun f(a: Int): String { var n = a; fun inc() { n += 1 }\n  listOf(1, 2).forEach { inc(); n += it }; return \"$n\" }", [(1, "6")]),
    ("runCatching", "fun f(a: Int): String { var n = a; fun g(): Int = runCatching { n += 1; n }.getOrDefault(0)\n  return \"${g()} $n\" }", [(1, "2 2")]),
    ("sortedBy", "fun f(a: Int): String { var sign = 1; fun g(): List<Int> = listOf(3, 1, 2).sortedBy { it * sign }\n  val x = g(); sign = -1; return \"$x ${g()}\" }", [(1, "[1, 2, 3] [3, 2, 1]")]),
    ("array captured", "fun f(a: Int): String { val c = intArrayOf(a); fun g(): () -> Int = { c[0]++ }\n  val x = g(); x(); return \"${x()} ${c[0]}\" }", [(1, "2 3")]),
    ("var of a list", "fun f(a: Int): String { var xs = listOf(a); fun g(): () -> Unit = { xs = xs + 5 }\n  val x = g(); x(); x(); return \"$xs\" }", [(1, "[1, 5, 5]")]),
    ("char var", "fun f(a: Int): String { var c = 'a'; fun g(): () -> Unit = { c = c + 1 }\n  val x = g(); x(); return \"$c\" }", [(1, "b")]),
    ("recursive unrelated lambda of same name", "fun f(a: Int): String { var i = 0; fun g(k: Int) { if (k > 0) { i += k; g(k - 1) } }\n  g(3); val z = listOf(1, 2).map { i -> i * 2 }; val q = { i: Int -> i }; return \"$i $z ${q(4)}\" }", [(1, "6 [2, 4] 4")]),
    ("local function of a lambda value", "fun f(a: Int): String { var n = a; val l = { fun g(): () -> Unit = { n += 1 }\n    g()(); g()() }\n  l(); return \"$n\" }", [(1, "3")]),
    ("named argument", "fun f(a: Int): String { var s = \"\"; fun g(x: Int, y: Int): () -> Unit { s += x; return { s += y } }\n  g(y = 1, x = 2)(); return s }", [(1, "21")]),
    ("nullable smart cast", "fun f(a: Int): String { var t: String? = \"q$a\"; fun g(): () -> Int = { val u = t; if (u == null) -1 else u.length }\n  val x = g(); val r = x(); t = null; return \"$r ${x()}\" }", [(1, "2 -1")]),
    ("kept in typed list", "fun f(a: Int): String { var n = 0; val xs: MutableList<(Int) -> Unit> = mutableListOf(); fun reg(k: Int) { xs.add({ n += it * k }) }\n  reg(1); reg(10); for (x in xs) x(a); return \"$n\" }", [(1, "11"), (3, "33")]),
    ("recursive, held lambda only called", "fun f(a: Int): String { var n = 0; fun go(k: Int) { val add = { x: Int -> n += x }; if (k == 0) return; add(k); go(k - 1); add(1) }\n  go(a); return \"$n\" }", [(1, "2"), (4, "14")]),
    ("recursive, lambda to a program function that calls it", "fun each55(k: Int, h: (Int) -> Unit) { for (i in 1..k) h(i) }\nfun f(a: Int): String { var n = 0; fun go(k: Int) { if (k == 0) return; each55(k) { n += it }; go(k - 1) }\n  go(a); return \"$n\" }", [(1, "1"), (4, "20")]),
    ("program function that stores it", "val kept56: MutableList<(Int) -> Unit> = mutableListOf()\nfun keep56(h: (Int) -> Unit) { kept56.add(h) }\nfun f(a: Int): String { kept56.clear(); var n = 0; fun g() { keep56 { n += it }; n += 100 }\n  g(); for (k in kept56) k(a); return \"$n\" }", [(1, "101"), (3, "103")]),
    ("program function that hands it on to one that stores it", "val kept57: MutableList<(Int) -> Unit> = mutableListOf()\nfun keep57(h: (Int) -> Unit) { kept57.add(h) }\nfun on57(h: (Int) -> Unit) { keep57(h) }\nfun f(a: Int): String { kept57.clear(); var n = 0; fun g() { on57 { n += it }; n += 100 }\n  g(); for (k in kept57) k(a); return \"$n\" }", [(1, "101"), (3, "103")]),
    ("stored by a program function, run inside", "val kept58: MutableList<() -> Unit> = mutableListOf()\nfun fire58() { for (k in kept58) k() }\nfun f(a: Int): String { kept58.clear(); var n = a; kept58.add({ n += 1 }); fun g(): Int { fire58(); return n }\n  return \"${g()} ${g()} $n\" }", [(1, "2 3 3")]),
    ("run by a getter", "val kept59: MutableList<() -> Unit> = mutableListOf()\nval fired59: Int get() { for (k in kept59) k(); return 7 }\nfun f(a: Int): String { kept59.clear(); var n = a; kept59.add({ n += 1 }); fun g(): Int { val x = fired59; return n + x }\n  return \"${g()} ${g()} $n\" }", [(1, "9 10 3")]),
    ("run by toString", "val kept60: MutableList<() -> Unit> = mutableListOf()\nclass Run60 { override fun toString(): String { for (k in kept60) k(); return \"r\" } }\nfun f(a: Int): String { kept60.clear(); var n = a; val r = Run60(); kept60.add({ n += 1 }); fun g(): String { val t = \"$r\"; return t + n }\n  return \"${g()} ${g()} $n\" }", [(1, "r2 r3 3")]),
    ("two closures of one function", "fun f(a: Int): String { var n = a; fun up(): () -> Unit = { n += 1 }\n  fun get(): () -> Int = { n }\n  val u = up(); val r = get(); u(); u(); return \"${r()} $n\" }", [(1, "3 3")]),
    ("closure in an if branch", "fun f(a: Int): String { var n = a; fun g(k: Int): () -> Int = if (k > 0) { { n += k; n } } else { { -n } }\n  val x = g(5); val y = g(0); x(); return \"${y()} $n\" }", [(1, "-6 6")]),
    ("when with a variable", "fun f(a: Int): String { var n = a; fun g(k: Int): () -> Int = when (val m = k * 2) { 0 -> { { n } }; else -> { { n += m; n } } }\n  val x = g(5); val y = g(0); x(); return \"${y()} $n\" }", [(1, "11 11")]),
    ("catch variable of the name", "fun f(a: Int): String { var e = a; fun g(k: Int) { if (k == 0) return; try { if (k > 1) throw IllegalStateException(\"m\") } catch (e: IllegalStateException) { val t = { e.message }; t() }; e += k; g(k - 1) }\n  g(3); return \"$e\" }", [(1, "7")]),
    ("destructured variables", "fun f(a: Int): String { var (x, y) = Pair(a, 2); fun g(): () -> Unit = { x += y; y += 1 }\n  val h = g(); h(); h(); return \"$x $y\" }", [(1, "6 4")]),
    ("for with a pair", "fun f(a: Int): String { var n = 0; val xs: MutableList<() -> Unit> = mutableListOf(); for ((i, v) in listOf(5, 6).withIndex()) { fun add() { xs.add({ n += i * v + a }) }\n    add() }\n  for (x in xs) x(); return \"$n\" }", [(1, "8")]),
    ("closure taken by reference", "fun f(a: Int): String { var n = a; fun inc(k: Int) { n += k }\n  val fs: List<(Int) -> Unit> = listOf(::inc, { n *= it }); fun all() { for (g in fs) g(3); n += 1 }\n  all(); return \"$n\" }", [(1, "13")]),
    ("invoke of a held lambda", "fun f(a: Int): String { var n = a; val inc = { n += 1 }; fun g() { inc.invoke(); n *= 2 }\n  g(); return \"$n\" }", [(1, "4")]),
    ("a local function between", "fun f(a: Int): String { var n = a; val inc = { n += 1 }; fun h() { inc() }\n  fun g() { h(); n *= 2 }\n  g(); return \"$n\" }", [(1, "4")]),
    ("quiet recursion beside a closure", "fun f(a: Int): String { var n = 0; val show = { \"<$n>\" }; fun go(k: Int) { if (k > 0) { n += k; go(k - 1) } }\n  go(a); return show() }", [(1, "<1>"), (4, "<10>")]),
    ("local class with functions of its own", "fun f(a: Int): String { class P(val x: Int) { fun q(): Int { var t = x; fun up(): () -> Unit = { t += 1 }\n    up()(); return t } }\n  return \"${P(a).q()}\" }", [(1, "2")]),
    ("init block", "object Ini74 { var v = 0\n  init { var t = 1; fun up(): () -> Unit = { t += 5 }\n    up()(); v = t } }\nfun f(a: Int): String = \"${Ini74.v + a}\"", [(1, "7")]),
    ("in a lambda inlined", "fun f(a: Int): String { var s = \"\"; listOf(1, 2).forEach { i -> var t = i; fun up(): () -> Unit = { t += a; s += t }\n    val u = up(); u(); u() }\n  return s }", [(1, "2334")]),
    ("result type char", "fun f(a: Int): String { var c = 'a'; fun get(): Char = c\n  val next = { c = c + a }; fun two(): Char { next(); return c }\n  return \"${two()} ${get()} $c\" }", [(1, "b b b")]),
    ("nullable result", "fun f(a: Int): String { var n: Int? = a; val drop = { n = null }; fun g(k: Int): Int? { if (k > 0) drop(); return n }\n  return \"${g(0)} ${g(1)} $n\" }", [(1, "1 null null")]),
    ("builder", "fun f(a: Int): String { var n = a; val xs = buildList<Int> { val inc = { n += 1 }; fun put() { inc(); add(n) }\n    put(); put() }\n  return \"$xs $n\" }", [(1, "[2, 3] 3")]),
    ("getOrPut with a local function", "fun f(a: Int): String { var n = a; val m = mutableMapOf<Int, Int>(); fun id(k: Int): Int = m.getOrPut(k) { n++ }\n  return \"${id(5)}${id(6)}${id(5)} $n\" }", [(1, "121 3")]),
    ("trailing lambda to a local function that keeps it", "fun f(a: Int): String { var n = a; val hs: MutableList<() -> Unit> = mutableListOf(); fun on(h: () -> Unit) { hs.add(h) }\n  fun setup() { on { n += 1 }; n *= 10 }\n  setup(); for (h in hs) h(); return \"$n\" }", [(1, "11")]),
    ("char results and parameters in a class", "class Chr86(val b: Char) { fun f(a: Int): String { var s = \"\"; fun next(c: Char): Char { s += c; return c + 1 }\n    fun own() = b\n    fun may(k: Int): Char? = if (k > 0) b else null\n    fun pick(k: Int) = if (k > 0) b else 'z'\n    return \"${next('a')} ${next(own())} ${own()} ${may(a)} ${may(0)} ${pick(a)}${pick(0)} $s ${next('x') - 'a'}\" } }\nfun f(a: Int): String = Chr86('q').f(a)", [(1, "b r q q null qz aq 24")]),
    ("char passed to a closure", "fun f(a: Int): String { var s = \"\"; val log = { t: String -> s += t }; fun put(c: Char, d: Char = '-'): Char { log(\"<\"); s += c; s += d; return d }\n  val r = put('x'); val q = put(d = 'y', c = 'b' + a); return \"$s $r$q\" }", [(1, "<x-<cy -y")]),
    ("run by an operator", "class Hub90 { var h: () -> Unit = { }\n  operator fun plus(k: Int): Int { val g = h; g(); return k } }\nfun f(a: Int): String { var n = a; val b = Hub90(); b.h = { n += 1 }; fun g(): Int { val t = b + 5; return n + t }\n  return \"${g()} ${g()} $n\" }", [(1, "7 8 3")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => _snippets.SelectMany(snippet => snippet.Outcomes.Select(outcome
    => new TestCaseData(snippet.Source, outcome.Argument, outcome.Value).SetArgDisplayNames(snippet.Name, $"{outcome.Argument}")));

  [TestCaseSource(nameof(Snippets))]
  public void TheVariable_IsTheOneOfTheFunctionAround(string source, int argument, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [argument])), Is.EqualTo(expected));

  private const string Recursion = "  fun go(k: Int) {\n    if (k > 0) {\n      BODY\n      go(k - 1)\n    }\n  }\n  go(a)\n  return n\n}";

  // Nothing else uses the variable while the function runs, and nothing keeps the copy: a function of the module as before.
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n" + Recursion, "n += k", "")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n" + Recursion, "listOf(1, 2).forEach { n += it * k }", "")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n" + Recursion, "val add = { x: Int -> n += x }\n      add(k)", "")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n" + Recursion, "each(k) { n += it }", "fun each(k: Int, h: (Int) -> Unit) {\n  for (i in 1..k) h(i)\n}\n")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n" + Recursion, "on(k) { n += it }", "fun each(k: Int, h: (Int) -> Unit) {\n  for (i in 1..k) h.invoke(i)\n}\nfun on(k: Int, h: (Int) -> Unit) {\n  each(k, h)\n  each(k) { h(it) }\n}\n")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n  val show = { n }\n  show()\n" + Recursion, "n += k", "")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n" + Recursion, "turn(k) { n += it }", "fun turn(k: Int, h: (Int) -> Unit) {\n  h(k)\n  if (k > 0) turn(k - 1, h)\n}\n")]
  [TestCase("fun f(a: Int): Int {\n  val m = a * 2\n  var n = 0\n  val q = { m }\n  q()\n" + Recursion, "val g = { x: Int -> x + m }\n      n += g(k) + q()", "")]
  public void AFunctionThatSharesNothing_StaysAFunctionOfTheModule(string source, string body, string before)
    => Assert.That(Import(before + source.Replace("BODY", body)).Functions.Select(function => function.Name), Does.Contain("f_go"));

  // What a function value cannot be is refused by name, where the copy would lose a write.
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n  val xs: MutableList<() -> Unit> = mutableListOf()\n" + Recursion, "xs.add({ n += k })", "", "the recursive local function 'go' that shares a variable with a closure")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n" + Recursion, "keep({ n += it })", "fun keep(h: (Int) -> Unit) {\n  val g = h\n  g(1)\n}\n", "the recursive local function 'go' that shares a variable with a closure")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n" + Recursion, "ping(k) { n += it }", "fun ping(k: Int, h: (Int) -> Unit) {\n  if (k > 0) pong(k, h)\n}\nfun pong(k: Int, h: (Int) -> Unit) {\n  ping(k - 1, h)\n}\n", "the recursive local function 'go' that shares a variable with a closure")]
  [TestCase("fun f(a: Int): Int {\n  var n = 0\n  val up = { n += 1 }\n" + Recursion, "up()\n      n += k", "", "the recursive local function 'go' that shares a variable with a closure")]
  [TestCase("fun f(a: Int): Int {\n  var n = a\n  fun g(vararg k: Int): () -> Unit = { n += k.size }\n  g(1, 2)()\n  return n\n}", "", "", "that shares a variable with a closure, with a vararg")]
  [TestCase("fun f(a: Int): Int {\n  var n = a\n  fun g(k: Int, m: Int = k): () -> Unit = { n += m }\n  g(1)()\n  return n\n}", "", "", "reads the parameter 'k'")]
  public void WhatNoFunctionValueCanBe_IsRefusedByName(string source, string body, string before, string expected) {
    var result = KotlinFrontend.Import("Snippet.kt", before + (body.Length == 0 ? source : source.Replace("BODY", body)));
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(expected));
    });
  }

}
