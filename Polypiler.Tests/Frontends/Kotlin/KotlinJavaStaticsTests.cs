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

  /// <summary>
  /// The constants of <c>java.lang.Double</c>, <c>Float</c>, <c>Integer</c> and <c>Long</c> by their full
  /// names, and <c>toHexString</c> (#3829), as the Java SE API defines them.
  /// </summary>
  [TestCase("fun f(a: Int): String = \"${java.lang.Double.MIN_NORMAL.toRawBits()} ${java.lang.Float.MIN_NORMAL.toRawBits()} ${java.lang.Double.MIN_NORMAL == 2.2250738585072014E-308}\"", 0, "4503599627370496 8388608 true")]
  [TestCase("fun f(a: Int): Boolean = java.lang.Double.MIN_NORMAL / (a + 2) < java.lang.Double.MIN_NORMAL && java.lang.Double.MIN_NORMAL / (a + 2) > 0.0", 0, "true")]
  [TestCase("fun f(a: Int): Boolean = kotlin.math.abs(a * 1e-310) < java.lang.Double.MIN_NORMAL", 1, "true")]
  [TestCase("fun f(a: Int): Boolean = kotlin.math.abs(a * 1e-300) < java.lang.Double.MIN_NORMAL", 1, "false")]
  [TestCase("fun f(a: Int): String = \"${java.lang.Integer.MAX_VALUE} ${java.lang.Long.MIN_VALUE} ${java.lang.Integer.SIZE} ${java.lang.Long.BYTES}\"", 0, "2147483647 -9223372036854775808 32 8")]
  [TestCase("fun f(a: Int): String = \"${java.lang.Double.MAX_VALUE == Double.MAX_VALUE} ${java.lang.Float.MIN_VALUE.toRawBits()} ${java.lang.Double.POSITIVE_INFINITY > Double.MAX_VALUE} ${java.lang.Float.NEGATIVE_INFINITY < -Float.MAX_VALUE} ${java.lang.Double.NaN.toRawBits()}\"", 0, "true 1 true true 9221120237041090560")]
  [TestCase("fun f(a: Int): String = \"${java.lang.Double.SIZE} ${java.lang.Float.BYTES}\"", 0, "64 4")]
  [TestCase("fun f(a: Int): String = java.lang.Long.toHexString(a.toLong()) + \" \" + java.lang.Integer.toHexString(-a) + \" \" + Integer.toHexString(a)", 255, "ff ffffff01 ff")]
  [TestCase("fun f(a: Int): String = java.lang.Long.toHexString(a.toLong()) + \" \" + java.lang.Integer.toHexString(a)", 0, "0 0")]
  [TestCase("fun f(a: Int): String = java.lang.Long.toHexString(-a.toLong()) + \" \" + Long.toHexString(Long.MIN_VALUE)", 1, "ffffffffffffffff 8000000000000000")]
  [TestCase("fun f(a: Int): String = java.lang.Integer.toHexString(Int.MIN_VALUE + a)", 0, "80000000")]
  public void ConstantsAndHexText_AsTheJdkGivesThem(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [TestCase("fun f(): Double = java.lang.Double.MIN_EXPONENT_X", "PLY1630")]
  [TestCase("fun f(): Int = java.lang.Integer.MIN_NORMAL", "PLY1630")]
  [TestCase("fun f(): Double = java.lang.Number.MAX_VALUE", "PLY1630")]
  public void OtherConstants_AreRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }

  private const string OwnJava = "class Box(val MIN_NORMAL: Int)\nclass Whole { fun toHexString(x: Int): String = \"own$x\" }\nclass Lang(val Double: Box, val Integer: Whole)\nclass J(val lang: Lang)\nfun made(a: Int): J = J(Lang(Box(a), Whole()))\n";

  /// <summary>Whatever the program itself names <c>java</c> hides the package, for a constant and for a call, as kotlinc resolves the name.</summary>
  [TestCase("fun f(a: Int): String {\n  val java = made(a)\n  return \"${java.lang.Double.MIN_NORMAL} \" + java.lang.Integer.toHexString(a)\n}")]
  [TestCase("fun g(java: J, a: Int): String = \"${java.lang.Double.MIN_NORMAL} \" + java.lang.Integer.toHexString(a)\nfun f(a: Int): String = g(made(a), a)")]
  [TestCase("val java = made(6)\nfun f(a: Int): String = \"${java.lang.Double.MIN_NORMAL} \" + java.lang.Integer.toHexString(a)")]
  [TestCase("class K(val java: J) {\n  fun g(a: Int): String = \"${java.lang.Double.MIN_NORMAL} \" + java.lang.Integer.toHexString(a)\n}\nfun f(a: Int): String = K(made(a)).g(a)")]
  [TestCase("class K(val java: J)\nfun K.g(a: Int): String = \"${java.lang.Double.MIN_NORMAL} \" + java.lang.Integer.toHexString(a)\nfun f(a: Int): String = K(made(a)).g(a)")]
  [TestCase("object java {\n  val lang = Lang(Box(6), Whole())\n}\nfun f(a: Int): String = \"${java.lang.Double.MIN_NORMAL} \" + java.lang.Integer.toHexString(a)")]
  public void ANameOfTheProgramCalledJava_HidesThePackage(string source)
    => Assert.That(Run(OwnJava + source, 6), Is.EqualTo("6 own6"));

  [TestCase("private fun hex(value: Long) = java.lang.Long.toHexString(value)\nfun f(a: Int): String = hex(a.toLong())", 255, "ff")]
  [TestCase("const val EPS = java.lang.Double.MIN_NORMAL\nprivate val T = IntArray(java.lang.Integer.SIZE)\nfun f(a: Int): String = \"${EPS.toRawBits()} ${T.size}\"", 0, "4503599627370496 32")]
  [TestCase("fun f(a: Int): String {\n  var x = 1\n  fun t(): Int { x = 9; return a }\n  return \"$x\" + java.lang.Integer.toHexString(t()) + \"$x\"\n}", 171, "1ab9")]
  [TestCase("fun g(x: Long?): String = if (x != null) java.lang.Long.toHexString(x) else \"none\"\nfun f(a: Int): String = g(a.toLong()) + g(null)", 26, "1anone")]
  public void ConstantsAndHexText_WhereProgramsUseThem(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

}
