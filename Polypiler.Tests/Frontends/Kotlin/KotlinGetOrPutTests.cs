using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>getOrPut</c> of a mutable map (#3428), inlined: the value of a key the map holds, else the lambda's,
/// put and given; the lambda runs only for a missing key, and one that throws puts nothing; a map of
/// nullable values stays refused. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinGetOrPutTests {

  private static string Run(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [0]));
  }

  // the lambda runs once, for the missing key, and the result is a receiver.
  [TestCase("fun f(a: Int): String { var made = 0; val m = mutableMapOf<Int, MutableList<Int>>(); m.getOrPut(1) { made++; mutableListOf() }.add(10); m.getOrPut(1) { made++; mutableListOf() }.add(11); return \"$m $made\" }", "{1=[10, 11]} 1")]
  // a counter, once per new key.
  [TestCase("fun f(a: Int): String { var next = 0; val ids = mutableMapOf<String, Int>(); return listOf(\"a\", \"b\", \"a\").map { ids.getOrPut(it) { ++next } }.toString() + \" $ids\" }", "[1, 2, 1] {a=1, b=2}")]
  // a LinkedHashMap gains the new key at its end and keeps a present one.
  [TestCase("fun f(a: Int): String { val l = linkedMapOf(3 to \"c\"); l.getOrPut(1) { \"a\" }; l.getOrPut(3) { \"q\" }; return \"$l\" }", "{3=c, 1=a}")]
  // a lambda that throws puts nothing.
  [TestCase("fun f(a: Int): String { val m = mutableMapOf(1 to \"a\"); val r = try { m.getOrPut(2) { error(\"boom\") } } catch (e: IllegalStateException) { e.message }; return \"$r $m\" }", "boom {1=a}")]
  // values of a class of the module.
  [TestCase("class Track(val id: Int) { val names = mutableListOf<String>() }\nfun f(a: Int): String { val tracks = mutableMapOf<Int, Track>(); tracks.getOrPut(4) { Track(4) }.names += \"x\"; tracks.getOrPut(4) { Track(5) }.names += \"y\"; val t = tracks.getValue(4); return \"${t.id} ${t.names} ${tracks.size}\" }", "4 [x, y] 1")]
  // the key is evaluated once, before the lambda.
  [TestCase("fun f(a: Int): String { var k = 0; val m = mutableMapOf<Int, Int>(); m.getOrPut(++k) { k * 10 }; m.getOrPut(++k) { k * 10 }; return \"$m\" }", "{1=10, 2=20}")]
  // a HashMap.
  [TestCase("fun f(a: Int): String { val m = HashMap<String, Int>(); m.getOrPut(\"q\") { 1 }; m.getOrPut(\"a\") { 2 }; return \"${m[\"q\"]} ${m[\"a\"]} ${m.size}\" }", "1 2 2")]
  // What stands before it in the statement is evaluated before it.
  [TestCase("var log = \"\"\nfun e(n: Int): Int { log += \"e$n;\"; return n }\nfun f(a: Int): String { val m = mutableMapOf<String, Int>(); return \"${e(1)} ${m.getOrPut(\"a\" + e(2)) { e(3) }} ${e(4)} $log\" }", "1 3 4 e1;e2;e3;e4;")]
  [TestCase("fun f(a: Int): String { val m = mutableMapOf<String, Int>(); var x = 1; val s = x + m.getOrPut(\"a\") { x = 5; 2 }; return \"$s $x\" }", "3 5")]
  [TestCase("fun f(a: Int): String { val m = mutableMapOf<String, Int>(); val b = m.size > 0 && m.getOrPut(\"a\") { 1 } == 1; return \"$b $m\" }", "false {}")]
  [TestCase("var log = \"\"\nfun e(n: Int): Int { log += \"e$n;\"; return n }\nfun f(a: Int): String { val m: MutableMap<String, Int>? = mutableMapOf(); return \"${e(1)} ${m?.getOrPut(\"a\") { e(2) }} $log\" }", "1 2 e1;e2;")]
  // A return out of the function in the lambda, after what stands before the call; a continue of the loop around it.
  [TestCase("var log = \"\"\nfun e(n: Int): Int { log += \"e$n;\"; return n }\nfun g(m: MutableMap<Int, Int>, k: Int): Int = e(1) + m.getOrPut(k) { if (k == 0) return e(3); 5 }\nfun f(a: Int): String { val m = mutableMapOf<Int, Int>(); return \"${g(m, 0)} ${g(m, 1)} $m $log\" }", "3 6 {1=5} e1;e3;e1;")]
  [TestCase("fun f(a: Int): String { val m = mutableMapOf<Int, Int>(); var t = 0; for (i in 0..9) { t += i + m.getOrPut(i % 3) { if (i == 1) continue; i } }; return \"$t $m\" }", "58 {0=0, 2=2, 1=4}")]
  public void TheValue_IsPutOnce(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  // A lambda with a parameter; a map of nullable values, whose null getOrPut counts as missing (kotlinc: a b {x=a, y=b}).
  [TestCase("fun f(a: Int): String {\n  val n = mutableMapOf<String, String?>(\"x\" to null)\n  return \"${n.getOrPut(\"x\") { \"a\" }}\"\n}", "of nullable elements is outside the imported subset")]
  [TestCase("fun f(a: Int): Int = mutableMapOf(1 to 2).getOrPut(a) { x -> 3 }", "the lambda of getOrPut takes 0 parameters")]
  public void WhatKotlinDoesNotHave_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
