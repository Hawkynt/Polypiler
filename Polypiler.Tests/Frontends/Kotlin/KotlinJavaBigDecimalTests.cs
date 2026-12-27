using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A double rounded to decimal places through <c>java.math.BigDecimal</c> (#2956). The outcomes, the bits of
/// the results, are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinJavaBigDecimalTests {

  private const string Source = "import java.math.BigDecimal\nimport java.math.RoundingMode\nfun p(v: Double): Float = BigDecimal(v).setScale(6, RoundingMode.HALF_EVEN).toFloat()\nfun q(v: Double): Double = BigDecimal(v).setScale(2, RoundingMode.HALF_EVEN).toDouble()\nfun f(a: Int): String {\n  val v = when (a) {\n    0 -> 1.0000005\n    1 -> 0.0000005\n    2 -> -0.0000001\n    3 -> -0.0\n    4 -> 1e300\n    5 -> 0.1f.toDouble()\n    6 -> 0.0000015\n    7 -> -2.5\n    else -> 1.0 / 3\n  }\n  return \"\" + p(v).toRawBits() + \" \" + q(v).toRawBits() + \" \" + q(0.125 * (a + 1)).toRawBits()\n}\nfun g(a: Int): String = try { \"\" + p(if (a == 0) Double.NaN else if (a == 1) Double.POSITIVE_INFINITY else if (a == 2) Double.NEGATIVE_INFINITY else 2.0).toRawBits() } catch (e: NumberFormatException) { \"nfe \" + e.message }";

  // Scales 0, 2 and 15 to Double, 6 and 15 to Float, over the values of value(a).
  private const string Boundaries = "import java.math.BigDecimal\nimport java.math.RoundingMode\n\nfun d0(v: Double): Double = BigDecimal(v).setScale(0, RoundingMode.HALF_EVEN).toDouble()\nfun d2(v: Double): Double = BigDecimal(v).setScale(2, RoundingMode.HALF_EVEN).toDouble()\nfun d15(v: Double): Double = BigDecimal(v).setScale(15, RoundingMode.HALF_EVEN).toDouble()\nfun f6(v: Double): Float = BigDecimal(v).setScale(6, RoundingMode.HALF_EVEN).toFloat()\nfun f15(v: Double): Float = BigDecimal(v).setScale(15, RoundingMode.HALF_EVEN).toFloat()\nfun value(a: Int): Double = when (a) {\n  0 -> 0.125\n  1 -> 0.375\n  2 -> 2.5\n  3 -> 3.5\n  4 -> -0.125\n  5 -> -2.5\n  6 -> 0.1250000000000001\n  7 -> 0.135\n  8 -> 1e20\n  9 -> 7.9e28\n  10 -> 1e29\n  11 -> 1.7976931348623157e308\n  12 -> Double.MIN_VALUE\n  13 -> 123456789012345678901234567890.0\n  14 -> 12345678901234567890123456789.0\n  15 -> -0.0000001\n  16 -> -0.4\n  17 -> 0.1\n  18 -> 16777217.0\n  19 -> 0.12499999999999999\n  20 -> 0.5\n  21 -> -0.5\n  22 -> 1.5\n  else -> 3.4028235677973366e38\n}\nfun f(a: Int): String {\n  val v = value(a)\n  return \"\" + d0(v).toRawBits() + \" \" + d2(v).toRawBits() + \" \" + d15(v).toRawBits() + \" \" + f6(v).toRawBits() + \" \" + f15(v).toRawBits()\n}";

  private static string Run(string function, int a, string source = Source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall(function, [a]));
  }

  // Above a tie, just below one, a negative value rounding to zero, -0.0, beyond Float.MAX_VALUE, a float
  // widened, a third; the third column the ties 0.125, 0.375, 0.625, 0.875 to the even digit.
  [TestCase("f", 0, "1065353224 4607182418800017408 4593311331947716280")]
  [TestCase("f", 1, "0 0 4598175219545276416")]
  [TestCase("f", 2, "0 0 4600517091351509074")]
  [TestCase("f", 3, "0 0 4602678819172646912")]
  [TestCase("f", 4, "2139095040 9094988921128908188 4603759683083215831")]
  [TestCase("f", 5, "1036831949 4591870180066957722 4604930618986332160")]
  [TestCase("f", 6, "906377149 0 4606101554889448489")]
  [TestCase("f", 7, "-1071644672 -4610560118520545280 4607182418800017408")]
  [TestCase("f", 8, "1051372191 4599616371426034975 4607722850755301868")]
  // A NaN and an infinity throw NumberFormatException, as the constructor does.
  [TestCase("g", 0, "nfe Infinite or NaN")]
  [TestCase("g", 1, "nfe Infinite or NaN")]
  [TestCase("g", 2, "nfe Infinite or NaN")]
  [TestCase("g", 3, "1073741824")]
  public void TheRoundedDecimal_IsTheJvms(string function, int a, string expected)
    => Assert.That(Run(function, a), Is.EqualTo(expected));

  // Exact ties to the even digit (0.125, 0.375, 2.5, 3.5, -0.125, -2.5, 0.5, -0.5, 1.5); just above and below
  // a tie; 0.135, which is no tie in binary; magnitudes beyond System.Decimal's; 29 and 30 digits; negative
  // values rounding to zero, which give 0.0; a Float between two floats (16777217) and the midpoint above
  // Float.MAX_VALUE, which is Infinity.
  [TestCase(0, "0 4593311331947716280 4593671619917905920 1040187392 1040187392")] // 0.125
  [TestCase(1, "0 4600517091351509074 4600427019358961664 1052770304 1052770304")] // 0.375
  [TestCase(2, "4611686018427387904 4612811918334230528 4612811918334230528 1075838976 1075838976")] // 2.5
  [TestCase(3, "4616189618054758400 4615063718147915776 4615063718147915776 1080033280 1080033280")] // 3.5
  [TestCase(4, "0 -4630060704907059528 -4629700416936869888 -1107296256 -1107296256")] // -0.125
  [TestCase(5, "-4611686018427387904 -4610560118520545280 -4610560118520545280 -1071644672 -1071644672")] // -2.5
  [TestCase(6, "0 4593851763903000740 4593671619917905920 1040187392 1040187392")] // 0.1250000000000001
  [TestCase(7, "0 4594212051873190380 4594031907888095560 1040858481 1040858481")] // 0.135
  [TestCase(8, "4906019910204099648 4906019910204099648 4906019910204099648 1621981420 1621981420")] // 1e20
  [TestCase(9, "5039502043952851698 5039502043952851698 5039502043952851698 1870611269 1870611269")] // 7.9e28
  [TestCase(10, "5040708725286295329 5040708725286295329 5040708725286295329 1872858888 1872858888")] // 1e29
  [TestCase(11, "9218868437227405311 9218868437227405311 9218868437227405311 2139095040 2139095040")] // Double.MAX_VALUE
  [TestCase(12, "0 0 0 0 0")] // Double.MIN_VALUE
  [TestCase(13, "5042042089369253694 5042042089369253694 5042042089369253694 1875342472 1875342472")] // a 30-digit value
  [TestCase(14, "5027127749293334373 5027127749293334373 5027127749293334373 1847562349 1847562349")] // a 29-digit value
  [TestCase(15, "0 0 -4721223822366429368 0 -1277771883")] // -0.0000001
  [TestCase(16, "0 -4622494657533077094 -4622494657533077094 -1093874483 -1093874483")] // -0.4
  [TestCase(17, "0 4591870180066957722 4591870180066957722 1036831949 1036831949")] // 0.1
  [TestCase(18, "4715268810125344768 4715268810125344768 4715268810125344768 1266679808 1266679808")] // 16777217.0
  [TestCase(19, "0 4593311331947716280 4593671619917905920 1040187392 1040187392")] // 0.12499999999999999
  [TestCase(20, "0 4602678819172646912 4602678819172646912 1056964608 1056964608")] // 0.5
  [TestCase(21, "0 -4620693217682128896 -4620693217682128896 -1090519040 -1090519040")] // -0.5
  [TestCase(22, "4611686018427387904 4609434218613702656 4609434218613702656 1069547520 1069547520")] // 1.5
  [TestCase(23, "5183643170835005440 5183643170835005440 5183643170835005440 2139095040 2139095040")] // 3.4028235677973366e38
  public void TheBoundaries_AreTheJvms(int a, string expected)
    => Assert.That(Run("f", a, Boundaries), Is.EqualTo(expected));

  // Every other rounding mode is refused by its name.
  [TestCase("UP")]
  [TestCase("DOWN")]
  [TestCase("CEILING")]
  [TestCase("FLOOR")]
  [TestCase("HALF_UP")]
  [TestCase("HALF_DOWN")]
  [TestCase("UNNECESSARY")]
  public void AnotherRoundingMode_IsRefusedByName(string mode)
    => OutsideTheSubset_IsRefused($"fun f(v: Double): Float = BigDecimal(v).setScale(6, RoundingMode.{mode}).toFloat()", $"RoundingMode.{mode}, a rounding but RoundingMode.HALF_EVEN");

  // A scale not constant, a scale beyond 15, a BigDecimal kept as a value, one of an Int.
  [TestCase("fun f(v: Double, n: Int): Float = BigDecimal(v).setScale(n, RoundingMode.HALF_EVEN).toFloat()", "a constant scale of 0 to 15")]
  [TestCase("fun f(v: Double): Float = BigDecimal(v).setScale(16, RoundingMode.HALF_EVEN).toFloat()", "a constant scale of 0 to 15")]
  [TestCase("fun f(v: Double): String = BigDecimal(v).toString()", "java.math.BigDecimal but as")]
  [TestCase("fun f(v: Int): Float = BigDecimal(v).setScale(6, RoundingMode.HALF_EVEN).toFloat()", "it takes a Double here")]
  public void OutsideTheSubset_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", "import java.math.BigDecimal\nimport java.math.RoundingMode\n" + source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
