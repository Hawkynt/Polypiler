using System;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The differences the driver checks of MediaDroyd found against <c>kotlinc</c>: the message of
/// <c>coerceIn</c> (#2721), the class of a negative array size (#2722). The fixture <c>Fidelity.kt</c> holds the behavior against <c>kotlinc</c>
/// and the compiled C#.
/// </summary>
[TestFixture]
public sealed class KotlinFidelityTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, params object[] arguments) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", arguments));

  private const string Catching = "try { \"ok \" + {0} } catch (e: IllegalArgumentException) { \"IAE \" + e.message }";

  private static string Coerced(string expression) => "fun f(a: Int): String = " + Catching.Replace("{0}", expression, StringComparison.Ordinal);

  // Each integer type writes its bounds as Kotlin writes them; the maximum first.
  [TestCase("5.coerceIn(3, a)", 1, "IAE Cannot coerce value to an empty range: maximum 1 is less than minimum 3.")]
  [TestCase("5.coerceIn(3, a)", -2147483648, "IAE Cannot coerce value to an empty range: maximum -2147483648 is less than minimum 3.")]
  [TestCase("5L.coerceIn(3L, a.toLong())", -1, "IAE Cannot coerce value to an empty range: maximum -1 is less than minimum 3.")]
  [TestCase("5.toByte().coerceIn(3.toByte(), a.toByte())", 255, "IAE Cannot coerce value to an empty range: maximum -1 is less than minimum 3.")]
  [TestCase("5.toShort().coerceIn(a.toShort(), 1.toShort())", 300, "IAE Cannot coerce value to an empty range: maximum 1 is less than minimum 300.")]
  [TestCase("5u.coerceIn(a.toUInt(), 1u)", -1, "IAE Cannot coerce value to an empty range: maximum 1 is less than minimum 4294967295.")]
  public void BoundsOutOfOrder_ThrowKotlinsMessage(string expression, int a, string expected)
    => Assert.That(Run(Coerced(expression), a), Is.EqualTo(expected));

  // On the bounds: equal bounds coerce, one apart in the wrong order throw.
  [TestCase(3, "ok 3")]
  [TestCase(2, "IAE Cannot coerce value to an empty range: maximum 2 is less than minimum 3.")]
  [TestCase(9, "ok 5")]
  public void TheBoundary_IsWhereTheBoundsCross(int a, string expected)
    => Assert.That(Run(Coerced("5.coerceIn(3, a)"), a), Is.EqualTo(expected));

  // A floating-point bound is Java's text, which the subset does not write: the short message.
  [Test]
  public void FloatingPointBounds_KeepTheShortMessage()
    => Assert.That(Run(Coerced("(if (2.5.coerceIn(3.0, a.toDouble()) > 0.0) 1 else 0)"), 1), Is.EqualTo("IAE Cannot coerce value to an empty range."));

  // A negative array size is the IR's overflow, which NegativeArraySizeException catches and ArithmeticException does not (#2722).
  [TestCase("IntArray(a).size", -1, "neg")]
  [TestCase("Array(a) { 0 }.size", -4, "neg")]
  [TestCase("arrayOfNulls<String>(a).size", -2, "neg")]
  [TestCase("IntArray(a).size", 0, "0")]
  [TestCase("IntArray(a).size", 3, "3")]
  [TestCase("10 / a", 0, "arith")]
  public void ANegativeSize_IsCaughtByItsOwnClass(string expression, int a, string expected)
    => Assert.That(Run($"fun f(a: Int): String = try {{ \"\" + {expression} }} catch (e: ArithmeticException) {{ \"arith\" }} catch (e: NegativeArraySizeException) {{ \"neg\" }}", a), Is.EqualTo(expected));

  [Test]
  public void ANegativeSize_IsNoArithmeticException()
    => Assert.That(Run("fun f(a: Int): String = try { \"\" + IntArray(a).size } catch (e: ArithmeticException) { \"arith\" } catch (e: RuntimeException) { \"runtime\" }", -3), Is.EqualTo("runtime"));

}
