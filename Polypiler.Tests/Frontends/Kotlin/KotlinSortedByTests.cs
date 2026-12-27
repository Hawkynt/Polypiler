using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>sortedBy</c> and <c>sortedByDescending</c> with a lambda (#2816): a new list sorted stably by the
/// lambda's keys - integers, strings by their UTF-16 units, floating-point numbers as <c>compareTo</c>
/// orders them (-0.0 below 0.0, NaN last) - equal keys in the order of the source. The outcomes are those
/// of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinSortedByTests {

  private static string Run(string source, int a) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a]));
  }

  private const string Ties = "fun f(a: Int): String = listOf(3, 1, 2, 1, a).sortedBy { it % 2 }.joinToString(\",\")";
  private const string Descending = "fun f(a: Int): String = listOf(\"bb\", \"a\", \"ccc\", \"d\", \"e$a\").sortedByDescending { it.length }.joinToString(\",\")";
  private const string Doubles = "fun f(a: Int): String = listOf(\"a\" to 1.0, \"b\" to -0.0, \"c\" to 0.0, \"d\" to Double.NaN, \"e\" to -1.5, \"f\" to a.toDouble()).sortedBy { it.second }.joinToString(\",\") { it.first }";
  private const string Strings = "fun f(a: Int): String = listOf(\"b\", \"B\", \"a\", \"$a\").sortedBy { it }.joinToString(\",\")";
  private const string Empty = "fun f(a: Int): String = listOf<Int>().sortedBy { it * a }.joinToString(\",\")";
  private const string Set = "fun f(a: Int): String = setOf(5, 3, 9, a).sortedByDescending { it }.joinToString(\",\")";
  private const string Records = "data class T(val unit: String, val ms: Map<Int, Double>)\n"
    + "fun f(a: Int): String { val ts = listOf(T(\"x\", mapOf(1 to 2.5)), T(\"y\", mapOf(1 to a.toDouble())), T(\"z\", mapOf(2 to 0.5))); return ts.sortedBy { it.ms.values.first() }.joinToString(\",\") { it.unit } }";
  private const string Floats = "fun f(a: Int): String = listOf(\"a\" to 1.5f, \"b\" to -0.0f, \"c\" to Float.NaN, \"d\" to a.toFloat()).sortedByDescending { it.second }.joinToString(\",\") { it.first }";
  private const string Longs = "fun f(a: Int): String = listOf(10L, -3L, a.toLong(), 7L).sortedBy { -it }.joinToString(\",\")";

  // Equal keys stay in order, ascending and descending; doubles and floats with -0.0 and NaN; strings; an empty list; a set; keys of a map's values; longs.
  [TestCase(Ties, 0, "2,0,3,1,1")]
  [TestCase(Ties, 3, "2,3,1,1,3")]
  [TestCase(Descending, 1, "ccc,bb,e1,a,d")]
  [TestCase(Doubles, 0, "e,b,c,f,a,d")]
  [TestCase(Doubles, 3, "e,b,c,a,f,d")]
  [TestCase(Strings, 0, "0,B,a,b")]
  [TestCase(Empty, 3, "")]
  [TestCase(Set, 0, "9,5,3,0")]
  [TestCase(Set, 3, "9,5,3")]
  [TestCase(Records, 0, "y,z,x")]
  [TestCase(Records, 1, "z,y,x")]
  [TestCase(Records, 3, "z,x,y")]
  [TestCase(Floats, 0, "c,a,d,b")]
  [TestCase(Floats, 3, "c,d,a,b")]
  [TestCase(Longs, 1, "10,7,1,-3")]
  public void SortedBy_IsAStableSortByTheKeys(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A key of a type without an order the subset has: a Boolean.
  [Test]
  public void AKeyOfAnotherType_IsRefused() {
    var result = KotlinFrontend.Import("Snippet.kt", "fun f(a: Int): Int = listOf(1, a).sortedBy { it > 0 }.size");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("sortedBy by"), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
