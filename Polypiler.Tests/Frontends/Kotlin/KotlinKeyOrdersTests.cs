using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>Floating-point, string, <c>Boolean</c> and enum keys of <c>maxBy</c>, <c>minBy</c>, <c>maxOf</c> and <c>minOf</c> (#4995). The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinKeyOrdersTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("minByOrNull: doubles", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ns(a).minByOrNull { it.v }?.n}\"", [(1, "3"), (2, "4"), (3, "4")]),
    ("minByOrNull: nan", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ms(a).minByOrNull { it.v }?.n}\"", [(1, "3"), (2, "2"), (3, "2")]),
    ("minByOrNull: floats", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ns(a).minByOrNull { kotlin.math.abs(it.v.toFloat() - 1f) }?.n}\"", [(1, "1"), (2, "3"), (3, "3")]),
    ("minByOrNull: strings", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${listOf(3, 20, 100, a).minByOrNull { \"$it\" }}\"", [(1, "1"), (2, "100"), (3, "100")]),
    ("minByOrNull: an enum", "enum class K { P, Q, R }\nfun f(a: Int): String = \"${listOf(3, 20, 100, a).minByOrNull { K.entries[it % 3] }}\"", [(1, "3"), (2, "3"), (3, "3")]),
    ("minByOrNull: a boolean", "fun f(a: Int): String = \"${listOf(3, 20, 100, a).minByOrNull { it > a + 2 }}\"", [(1, "3"), (2, "3"), (30, "3")]),
    ("minByOrNull: a byte", "fun f(a: Int): String = \"${listOf(3, 200, 100, a).minByOrNull { it.toByte() }}\"", [(1, "200"), (2, "200"), (3, "200")]),
    ("minByOrNull: an array", "fun f(a: Int): String = \"${doubleArrayOf(1.5, a * 1.0, 7.0).minByOrNull { kotlin.math.abs(it - 3.0) }}\"", [(1, "1.5"), (2, "2.0"), (3, "3.0")]),
    ("maxByOrNull: doubles", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ns(a).maxByOrNull { it.v }?.n}\"", [(1, "1"), (2, "3"), (3, "3")]),
    ("maxByOrNull: nan", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ms(a).maxByOrNull { it.v }?.n}\"", [(1, "4"), (2, "4"), (3, "4")]),
    ("maxByOrNull: floats", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ns(a).maxByOrNull { kotlin.math.abs(it.v.toFloat() - 1f) }?.n}\"", [(1, "3"), (2, "4"), (3, "4")]),
    ("maxByOrNull: strings", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${listOf(3, 20, 100, a).maxByOrNull { \"$it\" }}\"", [(1, "3"), (2, "3"), (3, "3")]),
    ("maxByOrNull: an enum", "enum class K { P, Q, R }\nfun f(a: Int): String = \"${listOf(3, 20, 100, a).maxByOrNull { K.entries[it % 3] }}\"", [(1, "20"), (2, "20"), (3, "20")]),
    ("maxByOrNull: a boolean", "fun f(a: Int): String = \"${listOf(3, 20, 100, a).maxByOrNull { it > a + 2 }}\"", [(1, "20"), (2, "20"), (30, "100")]),
    ("maxByOrNull: a byte", "fun f(a: Int): String = \"${listOf(3, 200, 100, a).maxByOrNull { it.toByte() }}\"", [(1, "100"), (2, "100"), (3, "100")]),
    ("maxByOrNull: an array", "fun f(a: Int): String = \"${doubleArrayOf(1.5, a * 1.0, 7.0).maxByOrNull { kotlin.math.abs(it - 3.0) }}\"", [(1, "7.0"), (2, "7.0"), (3, "7.0")]),
    ("minBy: doubles", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ns(a).minBy { it.v }.n}\"", [(1, "3"), (2, "4"), (3, "4")]),
    ("minBy: nan", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ms(a).minBy { it.v }.n}\"", [(1, "3"), (2, "2"), (3, "2")]),
    ("minBy: floats", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ns(a).minBy { kotlin.math.abs(it.v.toFloat() - 1f) }.n}\"", [(1, "1"), (2, "3"), (3, "3")]),
    ("minBy: strings", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${listOf(3, 20, 100, a).minBy { \"$it\" }}\"", [(1, "1"), (2, "100"), (3, "100")]),
    ("minBy: an enum", "enum class K { P, Q, R }\nfun f(a: Int): String = \"${listOf(3, 20, 100, a).minBy { K.entries[it % 3] }}\"", [(1, "3"), (2, "3"), (3, "3")]),
    ("minBy: a boolean", "fun f(a: Int): String = \"${listOf(3, 20, 100, a).minBy { it > a + 2 }}\"", [(1, "3"), (2, "3"), (30, "3")]),
    ("minBy: a byte", "fun f(a: Int): String = \"${listOf(3, 200, 100, a).minBy { it.toByte() }}\"", [(1, "200"), (2, "200"), (3, "200")]),
    ("minBy: an array", "fun f(a: Int): String = \"${doubleArrayOf(1.5, a * 1.0, 7.0).minBy { kotlin.math.abs(it - 3.0) }}\"", [(1, "1.5"), (2, "2.0"), (3, "3.0")]),
    ("maxBy: doubles", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ns(a).maxBy { it.v }.n}\"", [(1, "1"), (2, "3"), (3, "3")]),
    ("maxBy: nan", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ms(a).maxBy { it.v }.n}\"", [(1, "4"), (2, "4"), (3, "4")]),
    ("maxBy: floats", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ns(a).maxBy { kotlin.math.abs(it.v.toFloat() - 1f) }.n}\"", [(1, "3"), (2, "4"), (3, "4")]),
    ("maxBy: strings", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${listOf(3, 20, 100, a).maxBy { \"$it\" }}\"", [(1, "3"), (2, "3"), (3, "3")]),
    ("maxBy: an enum", "enum class K { P, Q, R }\nfun f(a: Int): String = \"${listOf(3, 20, 100, a).maxBy { K.entries[it % 3] }}\"", [(1, "20"), (2, "20"), (3, "20")]),
    ("maxBy: a boolean", "fun f(a: Int): String = \"${listOf(3, 20, 100, a).maxBy { it > a + 2 }}\"", [(1, "20"), (2, "20"), (30, "100")]),
    ("maxBy: a byte", "fun f(a: Int): String = \"${listOf(3, 200, 100, a).maxBy { it.toByte() }}\"", [(1, "100"), (2, "100"), (3, "100")]),
    ("maxBy: an array", "fun f(a: Int): String = \"${doubleArrayOf(1.5, a * 1.0, 7.0).maxBy { kotlin.math.abs(it - 3.0) }}\"", [(1, "7.0"), (2, "7.0"), (3, "7.0")]),
    ("minOf: doubles", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ns(a).minOf { it.v }}\"", [(1, "-0.5"), (2, "-0.5"), (3, "-0.5")]),
    ("minOf: nan", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ms(a).minOf { it.v }}\"", [(1, "NaN"), (2, "NaN")]),
    ("minOf: nan first", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ms(a).reversed().minOf { it.v }}\"", [(1, "NaN"), (2, "NaN")]),
    ("minOf: floats", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ns(a).minOf { it.v.toFloat() + 0.1f }}\"", [(1, "-0.4"), (2, "-0.4")]),
    ("minOf: strings", "fun f(a: Int): String = \"${listOf(3, 20, 100, a).minOf { \"$it\" }}\"", [(1, "1"), (2, "100"), (3, "100")]),
    ("minOf: none of them", "fun t(n: Int, g: () -> String): String = try { g() } catch (e: UnsupportedOperationException) { \"U \" + e.message } catch (e: NoSuchElementException) { \"N\" }\nfun f(a: Int): String = t(a) { \"${(1 until a).map { it }.minOf { it * 0.5 }}\" }", [(1, "N"), (2, "0.5"), (4, "0.5")]),
    ("minOf: signed zeros", "fun f(a: Int): String = \"${listOf(0.0, -0.0).minOf { it }} ${listOf(-0.0, 0.0).minOf { it }}\"", [(1, "-0.0 -0.0")]),
    ("maxOf: doubles", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ns(a).maxOf { it.v }}\"", [(1, "0.0"), (2, "0.5"), (3, "1.5")]),
    ("maxOf: nan", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ms(a).maxOf { it.v }}\"", [(1, "NaN"), (2, "NaN")]),
    ("maxOf: nan first", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ms(a).reversed().maxOf { it.v }}\"", [(1, "NaN"), (2, "NaN")]),
    ("maxOf: floats", "data class M(val n: Int, val v: Double)\nfun ms(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, Double.NaN))\nfun ns(a: Int) = listOf(M(1, 0.0), M(2, -0.0), M(3, a - 1.5), M(4, -0.5))\nfun f(a: Int): String = \"${ns(a).maxOf { it.v.toFloat() + 0.1f }}\"", [(1, "0.1"), (2, "0.6")]),
    ("maxOf: strings", "fun f(a: Int): String = \"${listOf(3, 20, 100, a).maxOf { \"$it\" }}\"", [(1, "3"), (2, "3"), (3, "3")]),
    ("maxOf: none of them", "fun t(n: Int, g: () -> String): String = try { g() } catch (e: UnsupportedOperationException) { \"U \" + e.message } catch (e: NoSuchElementException) { \"N\" }\nfun f(a: Int): String = t(a) { \"${(1 until a).map { it }.maxOf { it * 0.5 }}\" }", [(1, "N"), (2, "0.5"), (4, "1.5")]),
    ("maxOf: signed zeros", "fun f(a: Int): String = \"${listOf(0.0, -0.0).maxOf { it }} ${listOf(-0.0, 0.0).maxOf { it }}\"", [(1, "0.0 0.0")]),
    ("minByOrNull: the nearest rate", "fun near(xs: List<Pair<Int, Float>>): Int = xs.minByOrNull { kotlin.math.abs(it.second - 1f) }?.first ?: -1\nfun f(a: Int): String = \"${near(listOf(1 to 0.9f, a to 1.05f, 7 to 1.05f))} ${near(emptyList())}\"", [(3, "3 -1")]),
    ("minBy: characters", "\nfun f(a: Int): String = \"${\"hello\".minBy { it }.toString() + \"hello\".maxByOrNull { -it.code * a }}\"", [(1, "ee"), (2, "ee")]),
    ("maxOf: a long", "\nfun f(a: Int): String = \"${listOf(1, a).maxOf { it * 10000000000L }}\"", [(1, "10000000000"), (2, "20000000000")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void TheExtremeByAKey_IsKotlins(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  [TestCase("fun f(a: Int): Int = listOf(a).maxBy { listOf(it) }", "maxBy of List<Int> values is outside the imported subset")]
  [TestCase("enum class K { P, Q }\nfun f(a: Int): String = \"${listOf(a).maxOf { K.P }}\"", "maxOf of K values is outside the imported subset")]
  [TestCase("fun f(a: Int): Boolean = listOf(a).minOf { it > 1 }", "minOf of Boolean values is outside the imported subset")]
  [TestCase("fun n(a: Int): Int? = if (a > 1) a else null\nfun f(a: Int): Int? = listOf(n(a), n(2)).minByOrNull { it ?: 0 }", "minByOrNull of Int? elements is outside the imported subset")]
  [TestCase("fun n(a: Int): Int? = if (a > 1) a else null\nfun f(a: Int): Int? = listOf(n(a), n(2)).maxBy { it ?: 0 }", "maxBy of Int? elements is outside the imported subset")]
  public void AKeyKotlinOrdersOtherwise_IsRefusedByName(string source, string message)
    => Assert.That(() => KotlinOutcomes.Import(source), Throws.InvalidOperationException.With.Message.Contains(message));
}
