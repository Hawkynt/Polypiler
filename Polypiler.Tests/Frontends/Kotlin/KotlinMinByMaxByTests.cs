using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>minBy { … }</c> and <c>maxBy { … }</c> of a list or a set (#4196): the first element of the smallest or the
/// largest key, a <c>NoSuchElementException</c> where there is none. <c>minOfOrNull</c>, <c>maxOfOrNull</c> and
/// <c>firstNotNullOfOrNull</c> with a selector of a list or a set: the least or the greatest value of the selector,
/// or the first one that is not null, <c>null</c> where there is none. Every expected text is what kotlinc 2.4.21 on
/// openjdk 27 printed for the same function.
/// </summary>
[TestFixture]
public sealed class KotlinMinByMaxByTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  private const string Nearest = "data class Size(val width: Int, val height: Int) { val area: Int get() = width * height }\n"
    + "fun f(x: Int): String {\n  val tested = listOf(Size(4, 4) to 1.0, Size(8, 8) to 2.0, Size(2, 2) to 3.0)\n"
    + "  val (nearest, ms) = tested.minBy { kotlin.math.abs(it.first.area - x) }\n  return \"$nearest $ms\"\n}";
  private const string Empty = "fun f(a: Int): String = try { emptyList<Int>().minBy { it * a }.toString() } catch (e: NoSuchElementException) { \"nse\" }";

  // The selectors: a token per kind of value, the list in the order of the source, a map to look keys up in.
  private const string Selectors = "data class Token(val prefix: String, val n: Int, val plot: String?)\n"
    + "fun f(a: Int): String {\n"
    + "  val tokens = listOf(Token(\"abc\", a, null), Token(\"x\", 2, \"p$a\"), Token(\"long\", -a, \"q\"))\n"
    + "  val byKey = mapOf(\"b\" to 2)\n"
    + "  return \"${tokens.minOfOrNull { it.prefix.length }} ${tokens.maxOfOrNull { it.n }} "
    + "${emptyList<Token>().minOfOrNull { it.n }} ${tokens.minOfOrNull { it.n.toDouble() / 2 }} "
    + "${tokens.firstNotNullOfOrNull { it.plot }} ${tokens.firstNotNullOfOrNull { t -> t.plot?.takeIf { t.n > 100 } }} "
    + "${listOf(\"z\", \"b\", \"a\").firstNotNullOfOrNull { k -> byKey[k]?.takeIf { it > a } }} "
    + "${setOf(3, a, 7).minOfOrNull { it * it }}\"\n"
    + "}\n";

  // MediaDroyd's nearest size, both ways; ties keep the first, of pairs and strings; a set; one element; a Long key; an empty list.
  [TestCase(Nearest, 20, "Size(width=4, height=4) 1.0")]
  [TestCase(Nearest, 1, "Size(width=2, height=2) 3.0")]
  [TestCase("fun f(a: Int): String = listOf(1 to \"x\", 3 to \"y\", 3 to \"z\").maxBy { it.first * a }.second", 1, "y")]
  [TestCase("fun f(a: Int): String = listOf(\"bb\", \"a\", \"cc\").maxBy { it.length * a }", 1, "bb")]
  [TestCase("fun f(a: Int): String = setOf(4, 9, 2).minBy { -it * a }.toString()", 1, "9")]
  [TestCase("fun f(a: Int): String = listOf(7).maxBy { it * a }.toString()", 1, "7")]
  [TestCase("fun f(a: Int): String = listOf(3L, -2L).minBy { it * a }.toString()", 1, "-2")]
  [TestCase(Empty, 1, "nse")]
  public void MinByAndMaxBy_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [Test]
  public void AFloatingPointKey_IsRefusedByName()
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", "fun f(): Int = listOf(1, 2).minBy { it * 0.5 }").Diagnostics),
      Does.Contain("minBy of floating-point values, whose NaN Kotlin orders by its own rules, is outside the imported subset"));

  [Test]
  public void InCSharp_MinByAndMaxBy_GiveKotlinsValues() {
    var source = Nearest.Replace("fun f(x: Int)", "fun g(x: Int)") + "\n" + Empty.Replace("fun f(", "fun h(")
      + "\nfun f(): String = g(20) + \"|\" + g(1) + \"|\" + h(1)";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("Size(width=4, height=4) 1.0|Size(width=2, height=2) 3.0|nse"));
  }

  [TestCase(9, "1 9 null -4.5 p9 null null 9")]
  [TestCase(-1, "1 2 null -0.5 p-1 null 2 1")]
  [TestCase(0, "1 2 null 0.0 p0 null 2 0")]
  public void Selectors_HaveKotlinsMeaning(int a, string expected)
    => Assert.That(Run(Selectors, a), Is.EqualTo(expected));

  [Test]
  public void InCSharp_TheSelectors_GiveKotlinsValues() {
    var text = LegalizedCSharp.Emit(Import(Selectors), CSharpProfile.Default)[0].Content;
    var compiled = GeneratedCSharp.Compile(text, false);
    Assert.Multiple(() => {
      Assert.That(compiled.Method("f").Invoke(null, [9]), Is.EqualTo("1 9 null -4.5 p9 null null 9"), text);
      Assert.That(compiled.Method("f").Invoke(null, [-1]), Is.EqualTo("1 2 null -0.5 p-1 null 2 1"), text);
      Assert.That(compiled.Method("f").Invoke(null, [0]), Is.EqualTo("1 2 null 0.0 p0 null 2 0"), text);
    });
  }

  // kotlin.comparisons' maxOf and minOf of a Double or a Float are java.lang.Math's max and min: 0.0 is above -0.0, whichever comes first; a NaN stays.
  [TestCase("maxOfOrNull { it }", "0.0 0.0 NaN")]
  [TestCase("minOfOrNull { it }", "-0.0 -0.0 NaN")]
  [TestCase("maxOfOrNull { it.toFloat() }", "0.0 0.0 NaN")]
  [TestCase("minOfOrNull { it.toFloat() }", "-0.0 -0.0 NaN")]
  public void Selectors_OrderZerosAndNaNAsMathDoes(string call, string expected)
    => Assert.That(Run("fun f(a: Int): String {\n  val z = a.toDouble()\n"
      + $"  return \"${{listOf(-z, z).{call}}} ${{listOf(z, -z).{call}}} ${{listOf(1.0, z / z, 2.0).{call}}}\"\n}}\n", 0), Is.EqualTo(expected));

  // minOfWith, firstNotNullOf and a map receiver stay outside the subset, each refused by name.
  [TestCase("fun f(): Int? = listOf(1, 2).minOfWith(null) { it }", "minOfWith with a Comparator is outside the imported subset")]
  [TestCase("fun f(): Int? = listOf(1, 2).firstNotNullOf { it }", "the member 'firstNotNullOf'")]
  [TestCase("fun f(): Int? = mapOf(1 to 2).minOfOrNull { it.value }", "the member 'minOfOrNull' of a Map")]
  public void OtherMembers_AreRefusedByName(string source, string message)
    => Assert.That(string.Join("\n", KotlinFrontend.Import("Snippet.kt", source).Diagnostics), Does.Contain(message));
}
