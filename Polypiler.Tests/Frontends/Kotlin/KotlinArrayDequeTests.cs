using System;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>ArrayDeque</c> as the IR's list and the end functions of a mutable list (#2837): <c>addFirst</c>,
/// <c>addLast</c>, <c>removeFirst</c>, <c>removeLast</c> and their <c>OrNull</c> forms. The outcomes are
/// those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinArrayDequeTests {

  private static string Run(string source, int a) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a]));
  }

  private const string Window = "class Window(val size: Int) {\n  private val items = ArrayDeque<Int>()\n  fun push(x: Int): Int {\n    items.addLast(x)\n    while (items.size > size) items.removeFirst()\n    var t = 0\n    for (v in items) t += v\n    return t\n  }\n}\n"
    + "fun f(a: Int): String {\n  val w = Window(3)\n  var s = \"\"\n  for (i in 1..a + 2) s = s + w.push(i * 10) + \",\"\n  return s\n}";
  private const string Ends = "fun f(a: Int): String {\n  val d = ArrayDeque<String>()\n  d.addFirst(\"x\")\n  d.addLast(\"y$a\")\n  d.addFirst(\"w\")\n  val l = d.removeLast()\n  return d.joinToString(\"\") + l + d.size + d.first() + d.lastOrNull()\n}";
  private const string OrNull = "fun f(a: Int): String {\n  val l = mutableListOf(a, 2)\n  return \"\" + l.removeFirstOrNull() + l.removeLastOrNull() + l.removeFirstOrNull() + l.removeLastOrNull()\n}";
  private const string Empty = "fun f(a: Int): String = try {\n  val d = ArrayDeque<Int>()\n  if (a > 0) d.addLast(a)\n  \"\" + d.removeFirst()\n} catch (e: NoSuchElementException) {\n  \"none\"\n}";
  private const string Copied = "fun f(a: Int): String {\n  val d = ArrayDeque(listOf(a, 1, 2))\n  d.removeLast()\n  return d.joinToString(\",\")\n}";

  // A window over a growing input; both ends; the OrNull forms of a mutable list; an empty and a one-element deque; a deque copied from a list.
  [TestCase(Window, 0, "10,30,")]
  [TestCase(Window, 3, "10,30,60,90,120,")]
  [TestCase(Ends, 0, "wxy02wx")]
  [TestCase(Ends, 3, "wxy32wx")]
  [TestCase(OrNull, 0, "02nullnull")]
  [TestCase(OrNull, 3, "32nullnull")]
  [TestCase(Empty, 0, "none")]
  [TestCase(Empty, 3, "3")]
  [TestCase(Copied, 0, "0,1")]
  [TestCase(Copied, 3, "3,1")]
  public void TheDeque_IsKotlins(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

}
