using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The static functions of <c>java.lang.Integer</c> and <c>java.lang.Long</c> and
/// <c>System.arraycopy</c> (#2589), as the Java SE API defines them. The expected values are those of
/// the JDK the pinned kotlinc runs on.
/// </summary>
[TestFixture]
public sealed class KotlinJavaStaticsTests {

  private static string Run(string source, params object[] arguments) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", arguments));
  }

  [TestCase("fun f(a: Int): Int = Integer.numberOfLeadingZeros(a)", 1, "31")]
  [TestCase("fun f(a: Int): Int = Integer.numberOfLeadingZeros(a)", 0, "32")]
  [TestCase("fun f(a: Int): Int = Integer.numberOfLeadingZeros(a)", -1, "0")]
  [TestCase("fun f(a: Int): Int = Integer.numberOfTrailingZeros(a)", 8, "3")]
  [TestCase("fun f(a: Int): Int = Integer.numberOfTrailingZeros(a)", 0, "32")]
  [TestCase("fun f(a: Int): Int = Integer.bitCount(a)", -1, "32")]
  [TestCase("fun f(a: Int): Int = Integer.reverse(a)", 1, "-2147483648")]
  [TestCase("fun f(a: Int): Int = Integer.signum(a) * 10 + Integer.signum(-a)", 5, "9")]
  [TestCase("fun f(a: Int): Int = Integer.signum(a)", 0, "0")]
  [TestCase("fun f(a: Int): Int = Integer.rotateLeft(a, 1) + Integer.rotateRight(a, 1)", 1, "-2147483646")]
  [TestCase("fun f(a: Int): Int = Integer.lowestOneBit(a) * 100 + Integer.highestOneBit(a)", 12, "408")]
  [TestCase("fun f(a: Int): Int = Integer.lowestOneBit(a) + Integer.highestOneBit(a)", 0, "0")]
  [TestCase("fun f(a: Int): Int = Integer.highestOneBit(a)", -1, "-2147483648")]
  [TestCase("fun f(a: Int): Int = Integer.compare(a, 3) * 100 + Integer.compare(3, a) * 10 + Integer.compare(a, a)", 1, "-90")]
  [TestCase("fun f(a: Int): Int = Integer.compare(a, 3)", 3, "0")]
  [TestCase("fun f(a: Int): Int = java.lang.Long.numberOfLeadingZeros(a.toLong()) + Long.bitCount(-1L) + Long.numberOfTrailingZeros(0L)", 1, "191")]
  [TestCase("fun f(a: Int): Long = Long.highestOneBit(a.toLong()) + Long.reverse(1L) + Long.signum(-9L)", 6, "-9223372036854775805")]
  [TestCase("fun f(a: Int): Int = Long.compare(Long.MIN_VALUE, a.toLong())", 0, "-1")]
  public void IntegerAndLong_AsTheJdkComputes(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun code(t: IntArray): Int {\n  var c = 0\n  for (v in t) c = c * 10 + v\n  return c\n}\nfun f(a: Int): Int {\n  val s = intArrayOf(1, 2, 3, 4)\n  val t = IntArray(5)\n  System.arraycopy(s, 1, t, a, 2)\n  return code(t)\n}", 2, "230")]
  [TestCase("fun code(t: IntArray): Int {\n  var c = 0\n  for (v in t) c = c * 10 + v\n  return c\n}\nfun f(a: Int): Int {\n  val s = intArrayOf(1, 2, 3, 4)\n  System.arraycopy(s, 0, s, a, 3)\n  return code(s)\n}", 1, "1123")]
  [TestCase("fun f(a: Int): Int = try {\n  System.arraycopy(IntArray(2), 0, IntArray(2), a, 2)\n  0\n} catch (e: IndexOutOfBoundsException) {\n  -1\n}", 1, "-1")]
  public void Arraycopy_CopiesThroughABuffer(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f(a: Int): String = Integer.toHexString(a)", "PLY1630")]
  [TestCase("fun f(a: Int): Int = Integer.bitCount(a, a)", "PLY1630")]
  [TestCase("fun f(a: IntArray): Unit = System.arraycopy(a, 0, LongArray(1), 0, 1)", "PLY1620")]
  [TestCase("fun f(a: Int): Unit = System.arraycopy(a, 0, a, 0, 1)", "PLY1620")]
  public void OutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }

  // A class, a variable or an object of the file named Integer, Long or System is the file's own.
  [TestCase("object Integer {\n  fun bitCount(x: Int): Int = 7\n}\nfun f(a: Int): Int = Integer.bitCount(a)", 1, "7")]
  [TestCase("class System(val v: Int) {\n  fun arraycopy(a: Int, b: Int, c: Int, d: Int, e: Int): Int = v + a\n}\nfun f(a: Int): Int {\n  val System = System(3)\n  return System.arraycopy(a, 0, 0, 0, 0)\n}", 1, "4")]
  public void ADeclarationOfTheFile_IsNotJavas(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

}
