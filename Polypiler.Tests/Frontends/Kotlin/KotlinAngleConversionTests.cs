using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>Math.toRadians</c> and <c>Math.toDegrees</c> (#4366) with the bits of the JDK, which multiplies by
/// the constants of <c>java.lang.Math</c>. The expected values are those kotlinc 2.4.21 prints on
/// Temurin 27.
/// </summary>
[TestFixture]
public sealed class KotlinAngleConversionTests {

  private const string Angles = "fun f(a: Int): String {\n  val d = a * 30.0\n"
    + "  return \"${Math.toRadians(d)} ${Math.toDegrees(a.toDouble())} ${Math.toRadians(-0.0 * a)} ${Math.toRadians(Double.NaN)} ${Math.toRadians(1e308 * a)} ${Math.toDegrees(Double.POSITIVE_INFINITY)} ${java.lang.Math.toDegrees(Math.toRadians(d))}\"\n}\n";

  // A hash of the bits of both conversions of 3892 angles from -720.02 to 719.65.
  private const string Bits = "fun g(a: Int): Long {\n  var h = 0L\n  for (i in -1946 * a..1945 * a) {\n    val x = i * 0.37\n"
    + "    h = h * 31 + (Math.toRadians(x).toRawBits() xor Math.toDegrees(x).toRawBits())\n  }\n  return h\n}\n";

  private const string One = "0.5235987755982988 57.29577951308232 -0.0 NaN 1.7453292519943295E306 Infinity 29.999999999999996";
  private const string Zero = "0.0 0.0 -0.0 NaN 0.0 Infinity 0.0";
  private const long Hash = 3593132862156359276L;

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [TestCase(1, One)]
  [TestCase(0, Zero)]
  public void TheConversions_HaveTheBitsOfTheJdk(int a, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Angles), new PrototypeCall("f", [a])), Is.EqualTo(expected));

  [Test]
  public void EveryAngle_HasTheBitsOfTheJdk()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Bits), new PrototypeCall("g", [1])), Is.EqualTo(Hash.ToString()));

  [Test]
  public void TheConversions_RunInCSharp() {
    var text = LegalizedCSharp.Emit(Import(Angles + Bits), CSharpProfile.Default)[0].Content;
    var compiled = GeneratedCSharp.Compile(text, false);
    Assert.Multiple(() => {
      Assert.That(compiled.Method("f").Invoke(null, [1]), Is.EqualTo(One), text);
      Assert.That(compiled.Method("f").Invoke(null, [0]), Is.EqualTo(Zero), text);
      Assert.That(compiled.Method("g").Invoke(null, [1]), Is.EqualTo(Hash), text);
    });
  }

  // kotlinc refuses an Int or a Float argument, as Math takes a Double; two arguments name no function.
  [TestCase("fun f(a: Int): Double = Math.toRadians(a)", "PLY1601")]
  [TestCase("fun f(a: Float): Double = Math.toDegrees(a)", "PLY1601")]
  [TestCase("fun f(a: Double): Double = Math.toRadians(a, a)", "PLY1630")]
  public void OtherArguments_AreRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
    });
  }
}
