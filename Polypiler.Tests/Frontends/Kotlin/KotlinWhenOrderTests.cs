using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>What Kotlin evaluates before a <c>when</c> used as a value runs before its subject (#4733), and a default is read when its call is made (#4520), a property of the file reads what those above it left (#4979). The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinWhenOrderTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _whens = [
    ("the right operand", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = s(1) + when (s(a)) { 2 -> s(3); else -> 0 } + s(4); return \"$r $log\" }", [(1, "5 114"), (2, "8 1234")]),
    ("the second argument", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\nfun g(x: Int, y: Int, z: Int): String = \"$x$y$z \"\nfun f(a: Int): String { log = \"\"; return g(s(1), when (s(a)) { 2 -> s(3); else -> 0 }, s(4)) + log }", [(1, "104 114"), (2, "134 1234")]),
    ("a declared subject", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = s(1) + when (val z = s(a + 5)) { 7 -> z * s(3); else -> z } + s(4); return \"$r $log\" }", [(1, "11 164"), (2, "26 1734")]),
    ("the first operand", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = when (s(a)) { 2 -> s(3); else -> 0 } + s(4); return \"$r $log\" }", [(1, "4 14"), (2, "7 234")]),
    ("a val as the subject", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = s(1) + when (a) { 2 -> s(3); else -> 0 } + s(4); return \"$r $log\" }", [(1, "5 14"), (2, "8 134")]),
    ("a constant as the subject", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = s(1) + when (2) { 2 -> s(3); else -> 0 } + s(a); return \"$r $log\" }", [(1, "5 131"), (2, "6 132")]),
    ("a var the operand before it assigns", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; var x = a; val r = x++ * 10 + when (x) { 2 -> s(3); else -> x } + x; return \"$r $log\" }", [(1, "15 3"), (2, "26 ")]),
    ("a var the subject assigns", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; var x = a; val r = x + when (x++) { 1 -> x; else -> x * 10 } + x; return \"$r $x\" }", [(1, "5 2"), (2, "35 3")]),
    ("a subject that throws", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\nfun t(x: Int): Int = if (x > 1) throw IllegalStateException(\"t\") else x\nfun f(a: Int): String { log = \"\"; try { s(9) + when (t(s(a))) { 2 -> s(3); else -> 0 } } catch (e: IllegalStateException) { log += e.message }; return log }", [(1, "91"), (2, "92t")]),
    ("in a template", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; return \"${s(1)} ${when (s(a)) { 2 -> \"two\"; else -> \"one\" }} ${s(4)} $log\" }", [(1, "1 one 4 114"), (2, "1 two 4 124")]),
    ("without a subject", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = s(1) + when { s(a) == 2 -> s(3); s(6) == 6 -> s(7); else -> 0 } + s(4); return \"$r $log\" }", [(1, "12 11674"), (2, "8 1234")]),
    ("without a subject, a test that needs statements", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = s(1) + when { listOf(s(a), 5).map { s(it + 1) }.sum() == 9 -> s(3); else -> 0 } + s(4); return \"$r $log\" }", [(1, "5 11264"), (2, "8 123634")]),
    ("nested", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = s(1) + when (s(a)) { 2 -> s(5) + when (s(6)) { 6 -> s(7); else -> 0 }; else -> 0 } + s(4); return \"$r $log\" }", [(1, "5 114"), (2, "17 125674")]),
    ("two in one statement", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = when (s(a)) { 2 -> s(3); else -> 0 } + when (s(a + 1)) { 2 -> s(5); else -> s(6) }; return \"$r $log\" }", [(1, "5 125"), (2, "9 2336")]),
    ("a receiver of a call", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = s(8).toString() + when (s(a)) { 2 -> \"b\"; else -> \"a\" }.uppercase() + s(4); return \"$r $log\" }", [(1, "8A4 814"), (2, "8B4 824")]),
    ("getOrPut in a branch", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val m = mutableMapOf<Int, Int>(); val r = s(1) + when (a) { 2 -> m.getOrPut(s(3)) { s(5) }; else -> 0 } + s(4); return \"$r $log $m\" }", [(1, "5 14 {}"), (2, "10 1354 {3=5}")]),
    ("a branch that returns", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = s(1) + when (s(a)) { 2 -> return \"left $log\"; else -> 5 } + s(4); return \"$r $log\" }", [(1, "10 114"), (2, "left 12")]),
    ("a branch that continues", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; var r = 0; for (i in 1..3) r += s(i) * when (s(a + i)) { 4 -> continue; else -> 2 }; return \"$r $log\" }", [(1, "6 122334"), (2, "8 132435")]),
    ("a range and a type", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\nsealed class P\nclass Q(val n: Int) : P()\nclass R(val m: Int) : P()\nfun f(a: Int): String { log = \"\"; val x: P = if (a > 1) Q(1) else R(a); val r = s(1) + when (s(a)) { in 2..3 -> s(6); else -> 0 }; return \"$r ${s(7)}${when (x) { is Q -> x.n; else -> s(8) }} $log\" }", [(1, "1 78 1178"), (2, "7 71 1267")]),
    ("an entry of an enum", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\nenum class C { R, G }\nfun c(x: Int): C = if (x > 1) C.G else C.R\nfun f(a: Int): String { log = \"\"; return \"${s(1)}${when (c(s(a))) { C.R -> \"r\"; C.G -> \"g\" }}${s(4)} $log\" }", [(1, "1r4 114"), (2, "1g4 124")]),
    ("a Char", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = \"\" + s(1) + when (s(a)) { 2 -> 'x'; else -> 'y' } + s(4); return \"$r $log\" }", [(1, "1y4 114"), (2, "1x4 124")]),
    ("an argument of a constructor and a list", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\ndata class B(val x: Int, val y: Int)\nfun f(a: Int): String { log = \"\"; val l = listOf(s(1), when (val k = s(a)) { 2 -> k * 10; else -> k }, s(4)); val b = B(s(5), when (s(a)) { 2 -> 6; else -> 7 }); return \"$l $b $log\" }", [(1, "[1, 1, 4] B(x=5, y=7) 11451"), (2, "[1, 20, 4] B(x=5, y=6) 12452")]),
    ("right of and and of an elvis", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val n: Int? = if (a > 1) null else a; val r = s(1) == 1 && when (s(a)) { 2 -> true; else -> false }; val q = n ?: when (s(8)) { 8 -> s(9); else -> 0 }; return \"$r $q $log\" }", [(1, "false 1 11"), (2, "true 9 1289")]),
    ("a branch of an if", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = s(1) + if (a > 1) when (s(a)) { 2 -> s(3); else -> 0 } else s(5); return \"$r $log\" }", [(1, "6 15"), (2, "4 123")]),
    ("a while condition", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; var n = 0; while (s(n) + when (s(n + 5)) { 7 -> 9; else -> 0 } < 3) n++; return \"$n $log\" }", [(1, "2 051627"), (2, "2 051627")]),
    ("an index", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val x = intArrayOf(5, 6, 7); val r = x[s(0)] + x[when (s(a)) { 2 -> s(1); else -> 2 }]; x[s(1)] = when (s(a)) { 2 -> s(3); else -> 0 }; return \"$r ${x[1]} $log\" }", [(1, "12 0 0111"), (2, "11 3 021123")]),
    ("a property of an object", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\nclass B(var n: Int) { fun up(): Int = ++n }\nfun f(a: Int): String { log = \"\"; val b = B(a); val r = b.up() + when (b.n) { 2 -> 10; 3 -> 20; else -> 30 } + b.n; return \"$r\" }", [(1, "14"), (2, "26")]),
    ("a return and an expression body", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\nfun g(a: Int): String = \"${s(1) + when (s(a)) { 2 -> s(3); else -> s(5) }} \"\nfun f(a: Int): String { log = \"\"; return g(a) + log }", [(1, "6 115"), (2, "4 123")]),
    ("a lambda", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\n\nfun f(a: Int): String { log = \"\"; val r = listOf(1, 2).map { s(it) + when (s(it + a)) { 3 -> s(7); else -> 0 } }; return \"$r $log\" }", [(1, "[1, 9] 12237"), (2, "[8, 2] 13724")]),
    ("a property of the file", "var log = \"\"\nfun s(x: Int): Int { log += x; return x }\nval P = s(1) + when (s(2)) { 2 -> s(3); else -> 0 } + s(4)\nval L = log\nfun f(a: Int): String { log = \"\"; return \"$P $L\" }", [(1, "8 1234"), (2, "8 1234")])
  ];

  private static IEnumerable<TestCaseData> Whens() => KotlinOutcomes.Cases(_whens);

  [TestCaseSource(nameof(Whens))]
  public void AWhenAsAValue_RunsAfterWhatStandsBeforeIt(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _defaults = [
    ("of a property", "class R(var q: Int)\nfun bump(r: R): R { r.q++; return r }\nfun h(r: R, a: Int = r.q): Int = a\nfun f(a: Int): String { val r = R(a); return \"${h(bump(r))} ${h(bump(r))}\" }", [(1, "2 3"), (2, "3 4")]),
    ("an extension", "class R(var q: Int)\nfun bump(r: R): R { r.q++; return r }\nfun R.h(a: Int = this.q): Int = a\nfun f(a: Int): String { val r = R(a); return \"${bump(r).h()} ${bump(r).h()}\" }", [(1, "2 3"), (2, "3 4")]),
    ("a method", "class R(var q: Int) { fun h(a: Int = q): Int = a }\nfun bump(r: R): R { r.q++; return r }\nfun f(a: Int): String { val r = R(a); return \"${bump(r).h()} ${bump(r).h()} ${r.h()}\" }", [(1, "2 3 3"), (2, "3 4 4")]),
    ("alone", "class R(var q: Int)\nfun bump(r: R): R { r.q++; return r }\nfun h(r: R, a: Int = r.q): Int = a\nfun f(a: Int): String { val r = R(a); return \"${h(bump(r))}\" }", [(1, "2"), (2, "3")]),
    ("three operands", "class R(var q: Int)\nfun bump(r: R): R { r.q++; return r }\nfun h(r: R, a: Int = r.q, b: Int = a * 10): Int = a + b\nfun f(a: Int): String { val r = R(a); val x = h(bump(r)) * 100 + h(bump(r), b = r.q) - h(r); return \"$x\" }", [(1, "2173"), (2, "3264")]),
    ("a property before the call", "class R(var q: Int)\nfun bump(r: R): R { r.q++; return r }\nfun h(r: R, a: Int = r.q): Int = a\nfun f(a: Int): String { val r = R(a); return \"${r.q} ${h(bump(r))} ${r.q} ${h(bump(r))} ${r.q}\" }", [(1, "1 2 2 3 3"), (2, "2 3 3 4 4")]),
    ("a later argument without defaults", "class R(var q: Int)\nfun bump(r: R): R { r.q++; return r }\nfun h(r: R, a: Int = r.q): Int = a\nfun g(x: Int, y: R, z: Int): Int = x * 100 + y.q * 10 + z\nfun f(a: Int): String { val r = R(a); return \"${g(h(r), bump(r), h(bump(r)))}\" }", [(1, "133"), (2, "244")]),
    ("before a list and an inlined call", "class R(var q: Int)\nfun bump(r: R): R { r.q++; return r }\nfun h(r: R, a: Int = r.q): Int = a\nfun f(a: Int): String { val r = R(a); val x = h(r) + listOf(1, 2).map { bump(r).q }.sum() + h(r); return \"$x ${listOf(h(r), h(bump(r)), h(r))}\" }", [(1, "9 [3, 4, 4]"), (2, "13 [4, 5, 5]")]),
    ("named arguments out of order", "class R(var q: Int)\nfun bump(r: R): Int { r.q++; return r.q }\nfun h(x: Int, y: Int, z: Int): Int = x * 100 + y * 10 + z\nfun f(a: Int): String { val r = R(a); return \"${h(z = bump(r), y = r.q, x = bump(r))} ${h(y = bump(r), x = r.q, z = 0)}\" }", [(1, "322 440"), (2, "433 550")]),
    ("a constructor", "class R(var q: Int)\nfun bump(r: R): R { r.q++; return r }\ndata class D(val r: R, val a: Int = r.q)\nfun f(a: Int): String { val r = R(a); return \"${D(bump(r)).a} ${D(bump(r)).a}\" }", [(1, "2 3"), (2, "3 4")])
  ];

  private static IEnumerable<TestCaseData> Defaults() => KotlinOutcomes.Cases(_defaults);

  [TestCaseSource(nameof(Defaults))]
  public void ADefaultIsRead_WhenItsCallIsMade(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _files = [
    ("a var read below", "var log = \"\"\nvar n = 3\nfun s(x: Int): Int { log += x; n += x; return x }\nval P = s(1) + s(2)\nval L = log\nfun f(a: Int): String { log = \"\"; return \"$P $L\" }", [(1, "3 12"), (2, "3 12")]),
    ("in an expression and read again", "var log = \"\"\nvar n = 3\nfun s(x: Int): Int { log += x; n += x; return x }\nval P = s(1)\nval K = n * 2 + 1\nval M = K + 1\nval Q: Int = s(4)\nval O = \"<$log>\"\nfun f(a: Int): String { n = 0; log = \"\"; return \"$P $K $M $Q $O\" }", [(1, "1 9 10 4 <14>"), (2, "1 9 10 4 <14>")]),
    ("a var read above", "var log = \"\"\nvar n = 3\nfun s(x: Int): Int { log += x; n += x; return x }\nval L = log + n\nval P = s(1)\nval R = log + n\nfun f(a: Int): String { n = 0; log = \"\"; return \"$L $P $R\" }", [(1, "3 1 14"), (2, "3 1 14")]),
    ("nothing above runs", "var log = \"\"\nvar n = 3\nfun s(x: Int): Int { log += x; n += x; return x }\nval L = n + 4\nval M = L * 2\nfun f(a: Int): String { n = 0; return \"$L $M\" }", [(1, "7 14"), (2, "7 14")]),
    ("a var of a list and of a class", "class B(val k: Int)\nvar items = listOf(1)\nvar box: B? = null\nfun s(x: Int): Int { items = listOf(x, x); box = B(x); return x }\nval P = s(5)\nval L = items\nval M = items.size + 1\nval K = box\nfun f(a: Int): String { items = listOf(a); box = null; return \"$P $L $M ${K?.k}\" }", [(1, "5 [5, 5] 3 5"), (2, "5 [5, 5] 3 5")]),
    ("an element of an array in a var", "var t = intArrayOf(1, 2)\nfun s(x: Int): Int { t = intArrayOf(x, x); return x }\nval P = s(5)\nval Q = t[0]\nfun f(a: Int): String { t = intArrayOf(a); return \"$P $Q\" }", [(1, "5 5"), (2, "5 5")])
  ];

  private static IEnumerable<TestCaseData> Files() => KotlinOutcomes.Cases(_files);

  [TestCaseSource(nameof(Files))]
  public void APropertyOfTheFile_ReadsWhatThoseAboveItLeft(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  // A global holds one array for its whole life, so the one a var held at that place has no global of its own.
  [Test]
  public void AnArrayAVarHeld_IsRefusedByName()
    => Assert.That(() => KotlinOutcomes.Import("var t = intArrayOf(1, 2)\nfun s(x: Int): Int { t = intArrayOf(x, x); return x }\nval P = s(5)\nval U = t\nfun f(a: Int): String = \"$P ${U[0]}\""),
      Throws.InvalidOperationException.With.Message.Contains("'U' makes an array whose length is no constant"));

  // Nothing in front of the when, or nothing in it that runs first: no block and no variable more.
  [TestCase("fun s(x: Int): Int = x\nfun f(a: Int): Int = when (a) { 2 -> 3; else -> 0 } + s(4)")]
  [TestCase("fun s(x: Int): Int = x\nfun f(a: Int): Int = s(1) + when (a) { 2 -> 3; else -> 0 }")]
  [TestCase("fun s(x: Int): Int = x\nfun f(a: Int): Int = s(1) + when (2) { 2 -> a; else -> 0 }")]
  public void AWhenOfASettledSubject_NeedsNoBlock(string source)
    => Assert.That(KotlinOutcomes.Import(source).Functions.SelectMany(function => IrTree.Nodes(function.Body)), Has.None.InstanceOf<IrBlockValue>());

}
