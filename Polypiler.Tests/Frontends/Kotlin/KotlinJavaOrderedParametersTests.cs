using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A <c>HashMap</c> or a <c>HashSet</c> in the JVM's order where a <c>Map</c>, <c>MutableMap</c>, <c>Set</c> or
/// <c>MutableSet</c> is declared (#2796): the declared type takes the order, inferred over every place one
/// reaches it; one that takes both orders is refused. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinJavaOrderedParametersTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  private const string Keys = "fun keys(m: Map<String, Int>): String { var t = \"\"; for (k in m.keys) t += \"$k,\"; return t }\n";
  private const string Parameter = Keys + "fun f(a: Int): String { val h = HashMap<String, Int>(); h[\"b\"] = 1; h[\"a$a\"] = 2; h[\"c\"] = 3; return keys(h) }";
  private const string PassedOn = "fun inner(m: Map<String, Int>): String { var t = \"\"; for ((k, v) in m) t += \"$k=$v,\"; return t }\n"
    + "fun outer(m: MutableMap<String, Int>): String { m[\"d\"] = 4; return inner(m) }\n"
    + "fun f(a: Int): String { val h = hashMapOf(\"b\" to 1, \"a$a\" to 2); return outer(h) }";
  private const string SetParameter = "fun els(s: Set<String>): String { var t = \"\"; for (e in s) t += \"$e,\"; return t }\n"
    + "fun f(a: Int): String { val s = HashSet<String>(); s.add(\"b\"); s.add(\"a$a\"); s.add(\"c\"); return els(s) }";
  private const string Local = "fun f(a: Int): String { val m: MutableMap<String, Int> = HashMap(); m[\"b\"] = 1; m[\"a$a\"] = 2; m[\"c\"] = 3; var t = \"\"; for (k in m.keys) t += \"$k,\"; return t }";

  // A Map parameter, one passed on to another through a MutableMap, a Set parameter, a local declared MutableMap.
  [TestCase(Parameter, 0, "b,c,a0,")]
  [TestCase(Parameter, 1, "a1,b,c,")]
  [TestCase(Parameter, 3, "b,a3,c,")]
  [TestCase(PassedOn, 0, "d=4,b=1,a0=2,")]
  [TestCase(PassedOn, 1, "a1=2,d=4,b=1,")]
  [TestCase(SetParameter, 1, "a1,b,c,")]
  [TestCase(Local, 3, "b,a3,c,")]
  public void TheDeclaredType_TakesTheOrderOfTheJvm(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  /// <summary>The parameter is a map in the JVM's order; a Map parameter nothing passes a HashMap to stays one of the order of insertion.</summary>
  [Test]
  public void OnlyTheTypesAHashMapReaches_TakeIt() {
    var module = Import(Parameter + "\nfun other(m: Map<String, Int>): Int = m.size");
    Assert.Multiple(() => {
      Assert.That(module.Functions.Single(function => function.Name == "keys").Parameters[0].Type.Order, Is.EqualTo(MapOrder.JavaHash));
      Assert.That(module.Functions.Single(function => function.Name == "other").Parameters[0].Type.Order, Is.EqualTo(MapOrder.Insertion));
    });
  }

  /// <summary>A parameter a HashMap and a map of the order of insertion are both passed to is refused, naming both orders.</summary>
  [Test]
  public void BothOrders_AreRefused() {
    var result = KotlinFrontend.Import("Snippet.kt", Parameter + "\nfun g(a: Int): String = keys(mapOf(\"x\" to a))");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("in the order of insertion where a Map<String, Int> in the JVM's order of hashes is expected"), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
