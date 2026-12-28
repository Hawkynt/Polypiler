using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>java.time.LocalDateTime.of(…).toInstant(ZoneOffset.UTC).toEpochMilli()</c> (#3828): the milliseconds since
/// the epoch of a date and time read in UTC, and the <c>DateTimeException</c> of a field out of its range. The
/// expected values are those of the JDK the pinned kotlinc 2.4.21 runs on.
/// </summary>
[TestFixture]
public sealed class KotlinJavaTimeTests {

  private const string Qualified = "fun ms(y: Int, mo: Int, d: Int, h: Int, mi: Int, s: Int): Long = java.time.LocalDateTime.of(y, mo, d, h, mi, s).toInstant(java.time.ZoneOffset.UTC).toEpochMilli()\n";

  private const string Imported = "import java.time.LocalDateTime\nimport java.time.ZoneOffset\nfun ms(y: Int, mo: Int, d: Int, h: Int, mi: Int): Long = LocalDateTime.of(y, mo, d, h, mi).toInstant(ZoneOffset.UTC).toEpochMilli()\n";

  private const string Caught = "fun f(a: Int): String = try { \"${ms(%s)}\" } catch (e: RuntimeException) { e.message ?: \"none\" }";

  private static string Run(string source, int a) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(result.Module!, new PrototypeCall("f", [a]));
  }

  [TestCase("2024, 2, 29, 12, 30, a", 15, "1709209815000")]
  [TestCase("1970, 1, 1, 0, 0, a", 0, "0")]
  [TestCase("1969, 12, 31, 23, 59, a", 59, "-1000")]
  [TestCase("2019, 7, 4, 8, 9, a", 10, "1562227750000")]
  [TestCase("2000, 2, a, 0, 0, 0", 29, "951782400000")]
  [TestCase("1600, 3, 1, 0, 0, a", 0, "-11670912000000")]
  [TestCase("-1, 12, 31, 23, 59, a", 59, "-62167219201000")]
  [TestCase("999999999, 12, 31, 23, 59, a", 59, "long overflow")]
  [TestCase("-999999999, 1, 1, 0, 0, a", 0, "long overflow")]
  [TestCase("292278994, 8, 17, 7, 12, a", 55, "9223372036854775000")]
  [TestCase("292278994, 8, 17, 7, 12, a", 56, "long overflow")]
  [TestCase("-292275055, 5, 16, 16, 47, a", 5, "-9223372036854775000")]
  [TestCase("-292275055, 5, 16, 16, 47, a", 4, "long overflow")]
  [TestCase("2023, 2, a, 0, 0, 0", 29, "Invalid date 'February 29' as '2023' is not a leap year")]
  [TestCase("1900, 2, a, 0, 0, 0", 29, "Invalid date 'February 29' as '1900' is not a leap year")]
  [TestCase("2024, 2, a, 0, 0, 0", 30, "Invalid date 'FEBRUARY 30'")]
  [TestCase("2024, 4, a, 0, 0, 0", 31, "Invalid date 'APRIL 31'")]
  [TestCase("2024, 6, a, 0, 0, 0", 31, "Invalid date 'JUNE 31'")]
  [TestCase("2024, 9, a, 0, 0, 0", 31, "Invalid date 'SEPTEMBER 31'")]
  [TestCase("2024, 11, a, 0, 0, 0", 31, "Invalid date 'NOVEMBER 31'")]
  [TestCase("2024, a, 1, 0, 0, 0", 13, "Invalid value for MonthOfYear (valid values 1 - 12): 13")]
  [TestCase("2024, a, 1, 0, 0, 0", 0, "Invalid value for MonthOfYear (valid values 1 - 12): 0")]
  [TestCase("2024, 1, a, 0, 0, 0", 32, "Invalid value for DayOfMonth (valid values 1 - 28/31): 32")]
  [TestCase("2024, 1, 1, a, 0, 0", 24, "Invalid value for HourOfDay (valid values 0 - 23): 24")]
  [TestCase("2024, 1, 1, 0, a, 0", -1, "Invalid value for MinuteOfHour (valid values 0 - 59): -1")]
  [TestCase("2024, 1, 1, 0, 0, a", 60, "Invalid value for SecondOfMinute (valid values 0 - 59): 60")]
  [TestCase("2023, 2, 29, a, 0, 0", 24, "Invalid date 'February 29' as '2023' is not a leap year")]
  [TestCase("a, 1, 1, 0, 0, 0", int.MinValue, "Invalid value for Year (valid values -999999999 - 999999999): -2147483648")]
  public void AQualifiedDateTime_IsItsMillisecondsOrItsException(string fields, int a, string expected)
    => Assert.That(Run(Qualified + Caught.Replace("%s", fields, StringComparison.Ordinal), a), Is.EqualTo(expected));

  [TestCase(30, "1704198600000")]
  public void AnImportedDateTime_WithoutSeconds_IsItsMilliseconds(int a, string expected)
    => Assert.That(Run(Imported + "fun f(a: Int): Long = ms(2024, 1, 2, 12, a)", a), Is.EqualTo(expected));

  [TestCase(1, "1562227750000")]
  [TestCase(13, "-1")]
  public void NfoXmlsDateAdded_IsReadInUtc(int a, string expected) {
    const string Source = "fun f(a: Int): Long {\n  val v = listOf(0, 2019, 7 * a, 4, 8, 9, 10)\n  return runCatching {\n"
      + "    java.time.LocalDateTime.of(v[1], v[2], v[3], v[4], v[5], v[6])\n      .toInstant(java.time.ZoneOffset.UTC)\n      .toEpochMilli()\n  }.getOrNull() ?: -1\n}";
    Assert.That(Run(Source, a), Is.EqualTo(expected));
  }

  private const string Own = "class N { fun toEpochMilli(): Long = 43L }\nclass M { fun toInstant(zone: Int): N = N() }\n"
    + "class L { fun of(y: Int, mo: Int, d: Int, h: Int, mi: Int): M = M() }\nclass Z { val UTC: Int = 1 }\n"
    + "class T { val LocalDateTime: L = L()\n val ZoneOffset: Z = Z() }\nclass J { val time: T = T() }\n";

  private const string OwnObjects = "object LocalDateTime { fun of(y: Int, mo: Int, d: Int, h: Int, mi: Int): M = M() }\nobject ZoneOffset { val UTC: Int = 1 }\n";

  private const string OwnValues = "val LocalDateTime: L = L()\nval ZoneOffset: Z = Z()\n";

  private const string FullName = "java.time.LocalDateTime.of(2024, 1, 2, 3, a).toInstant(java.time.ZoneOffset.UTC).toEpochMilli()";

  private const string SimpleName = "LocalDateTime.of(2024, 1, 2, 3, a).toInstant(ZoneOffset.UTC).toEpochMilli()";

  private const string ByName = "import java.time.LocalDateTime\nimport java.time.ZoneOffset\n";

  private const string ByPackage = "import java.time.*\n";

  [TestCase("", "object java { val time: T = T() }\nfun f(a: Int): Long = " + FullName, "43", TestName = "AnObjectNamedJava_HidesThePackage")]
  [TestCase("", "val java: J = J()\nfun f(a: Int): Long = " + FullName, "43", TestName = "APropertyNamedJava_HidesThePackage")]
  [TestCase("", "class C { val java: J = J()\n fun g(a: Int): Long = " + FullName + " }\nfun f(a: Int): Long = C().g(a)", "43", TestName = "AMemberNamedJava_HidesThePackage")]
  [TestCase("", "class C { companion object { val java: J = J() }\n fun g(a: Int): Long = " + FullName + " }\nfun f(a: Int): Long = C().g(a)", "43", TestName = "ACompanionsPropertyNamedJava_HidesThePackage")]
  [TestCase("", "fun g(java: J, a: Int): Long = " + FullName + "\nfun f(a: Int): Long = g(J(), a)", "43", TestName = "AParameterNamedJava_HidesThePackage")]
  [TestCase(ByName, OwnValues + "fun f(a: Int): Long = " + SimpleName, "43", TestName = "AProperty_HidesTheClassImportedByName")]
  [TestCase(ByPackage, OwnValues + "fun f(a: Int): Long = " + SimpleName, "43", TestName = "AProperty_HidesTheClassImportedWithThePackage")]
  [TestCase(ByName, "class C { " + OwnValues + " fun g(a: Int): Long = " + SimpleName + " }\nfun f(a: Int): Long = C().g(a)", "43", TestName = "AMember_HidesTheClassImportedByName")]
  [TestCase(ByName, "class C { " + OwnObjects + " fun g(a: Int): Long = " + SimpleName + " }\nfun f(a: Int): Long = C().g(a)", "43", TestName = "ANestedObject_HidesTheClassImportedByName")]
  [TestCase(ByPackage, OwnObjects + "fun f(a: Int): Long = " + SimpleName, "43", TestName = "AnObjectOfTheFile_HidesTheClassImportedWithThePackage")]
  [TestCase(ByName, OwnObjects + "fun f(a: Int): Long = " + SimpleName, "1704164640000", TestName = "TheClassImportedByName_HidesAnObjectOfTheFile")]
  [TestCase(ByPackage, "fun f(a: Int): Long = " + SimpleName, "1704164640000", TestName = "TheClassImportedWithThePackage_IsTheJdks")]
  public void ANameOfTheProgram_IsReadAsKotlinResolvesIt(string imports, string body, string expected)
    => Assert.That(Run(imports + Own + body, 4), Is.EqualTo(expected));

  [TestCase(Qualified + "fun f(): Long = 0", "")]
  [TestCase("fun f(): Long = java.time.LocalDateTime.of(2024, 1, 2).toInstant(java.time.ZoneOffset.UTC).toEpochMilli()", "LocalDateTime.of but of a year")]
  [TestCase("fun f(): Long = LocalDateTime.of(2024, 1, 2, 3, 4).toInstant(ZoneOffset.UTC).toEpochMilli()", "LocalDateTime")]
  [TestCase("fun f(): Long = java.time.LocalDateTime.of(2024, 1, 2, 3, 4).toInstant(java.time.ZoneOffset.MAX).toEpochMilli()", "java")]
  public void OtherUses_AreRefused(string source, string reason) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    if (reason.Length == 0) {
      Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
      return;
    }

    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(reason), string.Join("\n", result.Diagnostics));
    });
  }
}
