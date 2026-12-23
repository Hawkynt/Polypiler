using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>HashMap</c> and <c>HashSet</c> whose order nothing reads (#2727): an insertion-ordered map or set
/// of the IR, as no use can tell the orders apart; any use that could keeps the JVM's order (#2777). The outcomes are those
/// of <c>kotlinc</c> 2.4.21; the fixture <c>HashOrder.kt</c> holds the behavior against it and the
/// compiled C#.
/// </summary>
[TestFixture]
public sealed class KotlinHashOrderTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  // A private property by index, put and getValue; a set by add and in; a public property through this; a declared type and clear; remove and containsKey.
  [TestCase("class C1 { private val m = HashMap<Int, Int>(); fun g(a: Int): Int { m[a] = a * 2; m.put(a + 1, 5); return m.getValue(a) + (m[a + 1] ?: 0) + m.size } }\nfun f(a: Int): Int = C1().g(a)", 0, "7")]
  [TestCase("class C1 { private val m = HashMap<Int, Int>(); fun g(a: Int): Int { m[a] = a * 2; m.put(a + 1, 5); return m.getValue(a) + (m[a + 1] ?: 0) + m.size } }\nfun f(a: Int): Int = C1().g(a)", 3, "13")]
  [TestCase("class C1 { private val m = HashMap<Int, Int>(); fun g(a: Int): Int { m[a] = a * 2; m.put(a + 1, 5); return m.getValue(a) + (m[a + 1] ?: 0) + m.size } }\nfun f(a: Int): Int = C1().g(a)", -2, "3")]
  [TestCase("fun f(a: Int): Int { val s = HashSet<String>(); s.add(\"x\"); s.add(\"y$a\"); s.add(\"x\"); return (if (\"x\" in s) 10 else 0) + (if (\"z\" !in s) 100 else 0) + s.size }", 0, "112")]
  [TestCase("fun f(a: Int): Int { val s = HashSet<String>(); s.add(\"x\"); s.add(\"y$a\"); s.add(\"x\"); return (if (\"x\" in s) 10 else 0) + (if (\"z\" !in s) 100 else 0) + s.size }", 3, "112")]
  [TestCase("fun f(a: Int): Int { val s = HashSet<String>(); s.add(\"x\"); s.add(\"y$a\"); s.add(\"x\"); return (if (\"x\" in s) 10 else 0) + (if (\"z\" !in s) 100 else 0) + s.size }", -2, "112")]
  [TestCase("class C3 { val m = hashMapOf<String, Int>(); fun g(a: Int): Int { this.m[\"k\"] = a; return if (this.m.containsKey(\"k\") && m.isNotEmpty()) this.m.getOrDefault(\"k\", 0) else -1 } }\nfun f(a: Int): Int = C3().g(a)", 0, "0")]
  [TestCase("class C3 { val m = hashMapOf<String, Int>(); fun g(a: Int): Int { this.m[\"k\"] = a; return if (this.m.containsKey(\"k\") && m.isNotEmpty()) this.m.getOrDefault(\"k\", 0) else -1 } }\nfun f(a: Int): Int = C3().g(a)", 3, "3")]
  [TestCase("class C3 { val m = hashMapOf<String, Int>(); fun g(a: Int): Int { this.m[\"k\"] = a; return if (this.m.containsKey(\"k\") && m.isNotEmpty()) this.m.getOrDefault(\"k\", 0) else -1 } }\nfun f(a: Int): Int = C3().g(a)", -2, "-2")]
  [TestCase("fun f(a: Int): Int { val m: HashMap<Int, String> = HashMap(); m[1] = \"a\"; m.clear(); return if (m.isEmpty()) a else -a }", 0, "0")]
  [TestCase("fun f(a: Int): Int { val m: HashMap<Int, String> = HashMap(); m[1] = \"a\"; m.clear(); return if (m.isEmpty()) a else -a }", 3, "3")]
  [TestCase("fun f(a: Int): Int { val m: HashMap<Int, String> = HashMap(); m[1] = \"a\"; m.clear(); return if (m.isEmpty()) a else -a }", -2, "-2")]
  [TestCase("fun f(a: Int): Int { val m = HashMap<Int, Int>(); m[a] = 1; m.remove(a); return if (m.containsKey(a)) 1 else m.size }", 0, "0")]
  [TestCase("fun f(a: Int): Int { val m = HashMap<Int, Int>(); m[a] = 1; m.remove(a); return if (m.containsKey(a)) 1 else m.size }", 3, "0")]
  [TestCase("fun f(a: Int): Int { val m = HashMap<Int, Int>(); m[a] = 1; m.remove(a); return if (m.containsKey(a)) 1 else m.size }", -2, "0")]
  public void AMapWhoseOrderNothingReads_IsImported(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  /// <summary>The map is an insertion-ordered map of the IR.</summary>
  [Test]
  public void TheMap_KeepsTheOrderOfInsertion() {
    var module = Import("class C {\n  private val m = HashMap<Int, Int>()\n  fun g(a: Int): Int {\n    m[a] = 1\n    return m.size\n  }\n}\nfun f(a: Int): Int = C().g(a)");
    var field = module.Types.OfType<IrClassType>().Single(type => type.Name == "C").Fields.Single();
    Assert.That(field.Type, Is.EqualTo(IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion)));
  }

  // Each use that reads the order, or could, keeps the JVM's order (#2777): an iteration, a template, a var, a safe call, the map returned, a capacity.
  [TestCase("fun f(a: Int): Int {\n  val m = HashMap<Int, Int>()\n  m[a] = 1\n  var t = 0\n  for (k in m.keys) t += k\n  return t\n}")]
  [TestCase("fun f(a: Int): Int {\n  val s = hashSetOf<Int>()\n  s.add(a)\n  var t = 0\n  for (k in s) t += k\n  return t\n}")]
  [TestCase("fun f(a: Int): String {\n  val m = HashMap<Int, Int>()\n  return \"$m\"\n}")]
  [TestCase("fun f(a: Int): Int {\n  var m = HashMap<Int, Int>()\n  m[a] = 1\n  return m.size\n}")]
  [TestCase("fun f(a: Int): Int {\n  val m = HashMap<Int, Int>()\n  return m?.size ?: 0\n}")]
  [TestCase("fun f(a: Int): HashMap<Int, Int> {\n  val m = HashMap<Int, Int>()\n  return m\n}")]
  [TestCase("fun f(a: Int): Int {\n  val m = HashMap<Int, Int>(16)\n  return m.size\n}")]
  // The map as the left side of in.
  [TestCase("fun f(a: Int): Boolean {\n  val m = HashMap<Int, Int>()\n  return m in listOf(m)\n}")]
  public void AMapWhoseOrderCouldBeRead_KeepsTheOrderOfTheJvm(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Module is { } module && IrCollections.JavaHashed(module).Count > 0, Is.True, string.Join(Environment.NewLine, result.Diagnostics));
  }

  // Uses outside the subset for reasons of their own: values and keys outside a loop, an argument where a Map is declared, a reference, a lambda over a map, a map as a key, a member that is not called.
  [TestCase("fun f(a: Int): Int {\n  val m = HashMap<Int, Int>()\n  m[a] = 1\n  return m.values.sum()\n}")]
  [TestCase("fun g(m: Map<Int, Int>): Int = m.size\nfun f(a: Int): Int {\n  val m = HashMap<Int, Int>()\n  return g(m)\n}")]
  [TestCase("fun f(a: Int): Int {\n  val m = HashMap<Int, Int>()\n  val r = m::get\n  return a\n}")]
  [TestCase("class C {\n  val m = HashMap<Int, Int>()\n}\nfun f(a: Int): Int = C().m.keys.size")]
  [TestCase("fun f(a: Int): Int {\n  val m = HashMap<Int, Int>()\n  m.forEach { (k, v) -> }\n  return a\n}")]
  [TestCase("fun f(a: Int): Int {\n  val m = HashMap<Int, Int>()\n  val o = mapOf(1 to m)\n  return listOf(1)[m.size] + (o[1]?.size ?: 0)\n}\nfun g(o: Map<HashMap<Int, Int>, Int>, m: HashMap<Int, Int>): Int = o[m] ?: 0")]
  [TestCase("fun f(a: Int): Int {\n  val m = HashMap<Int, Int>()\n  val r = listOf(m.isEmpty)\n  return a\n}")]
  public void AnOrderedUseOutsideTheSubset_IsRefusedForWhatItIs(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.None.Contains("LinkedHash"), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  /// <summary>Another variable of the name in the block: the map is no insertion-ordered one, and the run around it is refused (PLY1630).</summary>
  [Test]
  public void AMapSeenByAnotherVariable_IsNoInsertionOrderedOne() {
    var result = KotlinFrontend.Import("Snippet.kt", "fun f(a: Int): Int {\n  val m = HashMap<Int, Int>()\n  m[a] = 1\n  run {\n    val n = m\n  }\n  return a\n}");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain("PLY1630"), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

  /// <summary>A private property is looked at in its class alone, a variable in its block alone: a name of another scope does not count.</summary>
  [Test]
  public void TheSameNameElsewhere_DoesNotCount()
    => Assert.That(Run("class C {\n  private val m = HashMap<Int, Int>()\n  fun g(a: Int): Int {\n    m[a] = 2\n    return m[a] ?: 0\n  }\n}\nfun h(): Int {\n  val m = listOf(1, 2)\n  return m.size\n}\nfun f(a: Int): Int {\n  val m = C()\n  return m.g(a) + h()\n}", 4), Is.EqualTo("4"));

}
