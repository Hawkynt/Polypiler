using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>xs += ys</c>, <c>xs -= ys</c>, <c>addAll</c> and <c>removeAll</c> of a mutable list or set with many
/// elements on the right (#3417): the collection changed in place, so that every alias sees it, the
/// elements on the right read first, so that <c>xs += xs</c> doubles the list. The outcomes are those of
/// <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinAddAllTests {

  private static string Run(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [0]));
  }

  // lists, a set and an empty list appended, then an alias appended to.
  [TestCase("fun f(a: Int): String { val raw = mutableListOf(0); raw += listOf(1, 2); raw += setOf(3); raw += emptyList(); val alias = raw; alias += listOf(9); return \"$raw\" }", "[0, 1, 2, 3, 9]")]
  // a set drops what it holds.
  [TestCase("fun f(a: Int): String { val s = mutableSetOf(1); s += listOf(1, 2); s += setOf(2, 3); return \"$s\" }", "[1, 2, 3]")]
  // self-append doubles the list.
  [TestCase("fun f(a: Int): String { val raw = mutableListOf(0, 1); raw += raw; return \"$raw\" }", "[0, 1, 0, 1]")]
  // a function declared later.
  [TestCase("fun later(): List<Int> = listOf(7, 8)\nfun f(a: Int): String { val raw = mutableListOf<Int>(); raw += later(); return \"$raw\" }", "[7, 8]")]
  // removeAll of a list drops every equal element.
  [TestCase("fun f(a: Int): String { val raw = mutableListOf(1, 2, 1, 3, 2); raw -= listOf(1, 2); return \"$raw\" }", "[3]")]
  // a set minus a list, plus the list of an array.
  [TestCase("fun f(a: Int): String { val s = mutableSetOf(1, 2, 3); s -= listOf(2, 4); s += intArrayOf(9, 1).toList(); return \"$s\" }", "[1, 3, 9]")]
  // an array, a downTo and a stepped progression appended.
  [TestCase("fun f(a: Int): String { val raw = mutableListOf(1); raw += arrayOf(2, 3); raw += 10 downTo 8; raw += (1..9 step 4); return \"$raw\" }", "[1, 2, 3, 10, 9, 8, 1, 5, 9]")]
  // a property and a parameter.
  [TestCase("fun grow(xs: MutableList<Int>) { xs += listOf(5); xs += 6..7 }\nclass Box { val xs = ArrayList<Int>() }\nfun f(a: Int): String { val b = Box(); b.xs += listOf(1, 2); val p = mutableListOf(4); grow(p); return \"${b.xs} $p\" }", "[1, 2] [4, 5, 6, 7]")]
  // addAll and removeAll written out, with what they give.
  [TestCase("fun f(n: Int): String { val raw = mutableListOf(1, 2); val a = raw.addAll(listOf(3)); val b = raw.addAll(emptyList()); val c = raw.removeAll(listOf(9)); val d = raw.removeAll(setOf(1, 3)); return \"$a $b $c $d $raw\" }", "true false false true [2]")]
  // self-removal, a set plus itself, an empty left side.
  [TestCase("fun f(a: Int): String { val raw = mutableListOf(1, 2); raw -= raw; val s = mutableSetOf(1, 2); s += s; val e = mutableListOf<Int>(); e += emptyList(); e -= listOf(1); return \"$raw $s $e\" }", "[] [1, 2] []")]
  // a set's addAll and removeAll.
  [TestCase("fun f(n: Int): String { val s = mutableSetOf(1); val a = s.addAll(listOf(1)); val b = s.addAll(listOf(2)); val c = s.removeAll(listOf(5)); return \"$a $b $c $s\" }", "false true false [1, 2]")]
  // a null is an element of a list of nullable elements.
  [TestCase("fun f(a: Int): String { val l = mutableListOf<Int?>(1); l += null; l.add(null); val x: Int? = null; l += x; l += 4; return \"$l\" }", "[1, null, null, null, 4]")]
  [TestCase("fun f(a: Int): String { val l = mutableListOf<Int?>(1, null, 2, null); l -= listOf<Int?>(null, 1); return \"$l ${l.addAll(listOf(null, 5))} $l ${l.removeAll(listOf<Int?>(5))} $l\" }", "[2] true [2, null, 5] true [2, null]")]
  [TestCase("fun f(a: Int): String { val l = mutableListOf<Int?>(1, null, 2, null); val x: Int? = null; val r = l.remove(x); l -= x; l[0] = null; return \"$l $r ${l.contains(x)} ${l.indexOf(x)} ${l.contains(2)}\" }", "[null, 2] true true 0 true")]
  public void ManyElements_ChangeTheCollectionInPlace(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  // Elements of another type, written out and as an operator; a var of a read-only list stays refused; addAll of one element;
  // a right side the lowering refuses, reported as itself.
  [TestCase("fun f(a: Int): Int {\n  val xs = mutableListOf(1)\n  xs += listOf(\"a\")\n  return xs.size\n}", "whose elements are of another type")]
  [TestCase("fun f(a: Int): Int {\n  val xs = mutableSetOf(1L)\n  xs.addAll(listOf(1))\n  return xs.size\n}", "whose elements are of another type")]
  [TestCase("fun f(a: Int): Int {\n  var ro = listOf(1)\n  ro += listOf(2)\n  return ro.size\n}", "which Kotlin makes a new collection or finds ambiguous")]
  [TestCase("fun f(a: Int): Boolean = mutableListOf(1).addAll(a)", "takes a collection, an array or a progression of its elements")]
  [TestCase("fun f(a: Int): Int {\n  val xs = mutableListOf(1)\n  xs += nothing()\n  return xs.size\n}", "the function 'nothing' is not declared")]
  public void WhatKotlinDoesOtherwise_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
