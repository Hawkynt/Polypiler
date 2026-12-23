using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The differences the driver checks of MediaDroyd found against <c>kotlinc</c>: the message of
/// <c>coerceIn</c> (#2721), the class of a negative array size (#2722), the
/// properties of a public enum class (#2723), the bits of a NaN (#2724). The fixture <c>Fidelity.kt</c> holds the behavior against <c>kotlinc</c>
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

  private const string Patterns = "enum class Pattern(val label: String, val hint: Int, val dark: Boolean) {\n  LEVELS(\"Black and white\", 1, true),\n  GREYS(\"Grey steps\", 2, false)\n}\n";

  // The properties of a public enum class are its API, read by the file or not (#2723).
  [TestCase("label", "str")]
  [TestCase("hint", "i32")]
  [TestCase("dark", "bool")]
  public void APropertyNeverRead_IsAPublicFunction(string property, string type) {
    var getter = Import(Patterns).Functions.Single(function => function.Name == "Pattern." + property);
    Assert.That((getter.IsPublic, getter.ReturnType.ToString(), getter.Parameters.Single().Type.IsEnum), Is.EqualTo((true, type, true)));
  }

  [Test]
  public void APropertyRead_IsTheSamePublicFunction() {
    var module = Import(Patterns + "fun f(a: Int): String = Pattern.entries[a and 1].label");
    Assert.That(module.Functions.Count(function => function.Name == "Pattern.label"), Is.EqualTo(1));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [1])), Is.EqualTo("Grey steps"));
  }

  [Test]
  public void AnEnumWithOneEntryAndNoProperties_HasNoFunction()
    => Assert.That(Import("enum class One { ONLY }\nfun f(a: Int): Int = One.ONLY.ordinal + a").Functions.Select(function => function.Name), Is.EqualTo(new[] { "f" }));

  [Test]
  public void APrivateEnumClass_KeepsItsPropertiesToItself()
    => Assert.That(Import("private " + Patterns + "fun f(a: Int): Int = a").Functions.Select(function => function.Name), Is.EqualTo(new[] { "f" }));

  // A NaN of the source has Java's bits; toBits collapses every NaN to it, and keeps any other value's bits (#2724).
  [TestCase("fun f(a: Int): Int = Float.NaN.toRawBits() + a", 0, "2143289344")]
  [TestCase("fun f(a: Int): Long = Double.NaN.toRawBits() + a", 0, "9221120237041090560")]
  [TestCase("fun f(a: Int): Int = \"NaN\".toFloatOrNull()!!.toRawBits() + a", 0, "2143289344")]
  [TestCase("fun f(a: Int): Long = \" -NaN\".toDoubleOrNull()?.toRawBits() ?: a.toLong()", 0, "9221120237041090560")]
  [TestCase("fun f(a: Int): Int = Float.fromBits(a).toBits()", -1, "2143289344")]
  [TestCase("fun f(a: Int): Int = Float.fromBits(a).toBits()", 2139095041, "2143289344")]
  [TestCase("fun f(a: Int): Int = Float.fromBits(a).toBits()", 2139095040, "2139095040")]
  [TestCase("fun f(a: Int): Int = Float.fromBits(a).toBits()", -2147483648, "-2147483648")]
  [TestCase("fun f(a: Int): Int = Float.fromBits(a).toBits()", 1, "1")]
  [TestCase("fun f(a: Int): Long = Double.fromBits(a.toLong()).toBits()", -1, "9221120237041090560")]
  [TestCase("fun f(a: Int): Long = Double.fromBits(a.toLong()).toBits()", 7, "7")]
  public void NaNs_HaveJavasBits(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

}
