using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>listOfNotNull(…)</c> (#2833): a new list of the arguments that are not null, in order, each argument
/// evaluated once. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinListOfNotNullTests {

  private static string Run(string source, int a) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a]));
  }

  private const string Integers = "fun f(a: Int): String = listOfNotNull(a.takeIf { it > 0 }, 5, null, \"xy\".length).joinToString(\",\")";
  private const string Strings = "fun f(a: Int): String {\n  val s: String? = if (a > 1) \"s$a\" else null\n  return listOfNotNull(\"a\", s, \"b\".takeIf { a == 0 }).joinToString(\"|\")\n}";
  private const string Empty = "fun f(a: Int): Int {\n  val e: List<Int> = listOfNotNull()\n  return e.size + a\n}";
  private const string Effects = "class L {\n  var log = \"\"\n  fun g(x: Int): Int? {\n    log += \"a\"\n    return if (x > 0) x else null\n  }\n  fun h(x: Int): Int {\n    log += \"b\"\n    return x * 2\n  }\n}\n"
    + "fun f(a: Int): String {\n  val o = L()\n  val l = listOfNotNull(o.g(a), o.h(a))\n  return o.log + l.joinToString(\",\")\n}";
  private const string AllNull = "fun f(a: Int): Int {\n  val n: Int? = null\n  return listOfNotNull(n, null, a.takeIf { it > 9 }).size\n}";

  // Integers and strings, some null; no argument; arguments with effects, run once in order; every argument null.
  [TestCase(Integers, 0, "5,2")]
  [TestCase(Integers, 3, "3,5,2")]
  [TestCase(Strings, 0, "a|b")]
  [TestCase(Strings, 3, "a|s3")]
  [TestCase(Empty, 3, "3")]
  [TestCase(Effects, 0, "ab0")]
  [TestCase(Effects, 3, "ab3,6")]
  [TestCase(AllNull, 3, "0")]
  public void TheArgumentsThatAreNotNull_AreTheList(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A spread argument; a list of characters; nothing to give the element type.
  [TestCase("fun f(a: Int): Int = listOfNotNull(*arrayOf(a)).size", "a named or spread argument of listOfNotNull")]
  [TestCase("typealias W = UShort\nfun f(a: Int): Int = listOfNotNull('c', null).size + a", "a collection of Char")]
  [TestCase("fun f(a: Int): Int = listOfNotNull(null).size + a", "list")]
  public void OutsideTheSubset_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
