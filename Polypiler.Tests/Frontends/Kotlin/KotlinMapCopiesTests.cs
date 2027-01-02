using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary><c>LinkedHashMap(m)</c> copies a map in its order (#5008). The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinMapCopiesTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("copy: LinkedHashMap of a map", "fun f(a: Int): String { val t = mapOf(3 to 1.5, 1 to 2.5); val all = LinkedHashMap(t); all[a] = 9.0; all[7] = 4.0; return \"$all $t\" }", [(1, "{3=1.5, 1=9.0, 7=4.0} {3=1.5, 1=2.5}"), (2, "{3=1.5, 1=2.5, 2=9.0, 7=4.0} {3=1.5, 1=2.5}"), (3, "{3=9.0, 1=2.5, 7=4.0} {3=1.5, 1=2.5}")]),
    ("copy: of a mutable map", "fun f(a: Int): String { val t = mutableMapOf(\"b\" to 1, \"a\" to 2); val c: MutableMap<String, Int> = LinkedHashMap(t); t[\"z\"] = a; c.remove(\"b\"); return \"$c $t\" }", [(1, "{a=2} {b=1, a=2, z=1}"), (2, "{a=2} {b=1, a=2, z=2}")]),
    ("copy: declared types", "fun f(a: Int): String { val t = mapOf(\"b\" to a); val c = LinkedHashMap<String, Int>(t); val d: LinkedHashMap<String, Int> = LinkedHashMap(t); c[\"q\"] = 1; return \"$c $d\" }", [(1, "{b=1, q=1} {b=1}"), (2, "{b=2, q=1} {b=2}")]),
    ("copy: of an argument", "fun g(times: Map<Int, Double>, h: Int, s: Int): Map<Int, Double> { val all = LinkedHashMap(times); all[h.takeIf { it != 0 } ?: s] = 99.0; return all }\nfun f(a: Int): String = \"${g(mapOf(4 to 1.0), a - 1, 5)}\"", [(1, "{4=1.0, 5=99.0}"), (2, "{4=1.0, 1=99.0}")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void TheCopy_IsAMapOfItsOwn(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  [TestCase("fun f(a: Int): Int { val t = mapOf(1 to a); val c = LinkedHashMap<Int, Int?>(t); return c.size }", "a Map<Int, Int?> of nullable elements")]
  [TestCase("fun f(a: Int): Int = LinkedHashMap<Int, Int>(listOf(a)).size", "LinkedHashMap of a List<Int>")]
  public void WhatTheSubsetLacks_IsRefusedByName(string source, string message)
    => Assert.That(() => KotlinOutcomes.Import(source), Throws.InvalidOperationException.With.Message.Contains(message));

}
