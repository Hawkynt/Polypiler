using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Tests.Float.Support;

namespace Polypiler.Tests.Float;

/// <summary>
/// <c>PowInteger</c> (#649): a float base raised to an <c>i32</c> exponent, <c>Pow</c> of IEEE 754-2019 §9.2.1 at the
/// exponent's value. The reference vectors of <c>pow</c> whose exponent is an <c>i32</c> are its oracle (computed with GNU
/// MPFR, #650); the special values of the operation table run through the interpreter and the compiled implementation in
/// <see cref="ExactOperationTests"/>. The <c>float</c> form takes <c>PowF</c> while the exponent is a <c>float</c> exactly,
/// |n| ≤ 2^24, and the <c>double</c> power rounded once beyond.
/// </summary>
[TestFixture]
public sealed class PowIntegerTests {

  private const int Exact = 1 << 24;

  /// <summary>The <c>pow</c> vectors of a format whose exponent is an integer an <c>int</c> holds, as base, exponent and result.</summary>
  private static List<(double X, int N, FloatVector Vector)> Integral(IrType format) {
    var integral = new List<(double, int, FloatVector)>();
    foreach (var vector in FloatVectors.Of("pow", format)) {
      var y = FloatVectors.Value(format, vector.Operands[1]);
      if (Math.Floor(y) == y && y is >= int.MinValue and <= int.MaxValue)
        integral.Add((FloatVectors.Value(format, vector.Operands[0]), (int)y, vector));
    }

    return integral;
  }

  /// <summary>Test design, happy path: every reference vector of <c>pow</c> with an integral exponent, in <c>double</c>.</summary>
  [Test]
  public void PowInteger_MeetsEveryPowVectorWithAnIntegralExponent() {
    var vectors = Integral(IrType.F64);
    Assert.That(vectors, Has.Count.GreaterThan(100));
    var failures = new List<string>();
    foreach (var (x, n, vector) in vectors) {
      var actual = BitConverter.DoubleToInt64Bits(FloatOperations.PowInteger(x, n));
      if (!FloatVectors.Same(IrType.F64, vector.Result, actual))
        failures.Add($"{vector}: expected {vector.Result:x}, got {actual:x}");
    }

    Assert.That(failures, Is.Empty);
  }

  /// <summary>Test design, happy path: every reference vector of <c>pow</c> with an integral exponent, in <c>float</c>.</summary>
  [Test]
  public void PowIntegerF_MeetsEveryPowVectorWithAnIntegralExponent() {
    var vectors = Integral(IrType.F32);
    Assert.That(vectors, Has.Count.GreaterThan(100));
    var failures = new List<string>();
    foreach (var (x, n, vector) in vectors) {
      var actual = (long)BitConverter.SingleToInt32Bits(FloatOperations.PowIntegerF((float)x, n));
      if (!FloatVectors.Same(IrType.F32, vector.Result, actual))
        failures.Add($"{vector}: expected {vector.Result:x}, got {actual:x}");
    }

    Assert.That(failures, Is.Empty);
  }

  /// <summary>
  /// Test design, boundaries: the <c>float</c> form on either side of 2^24, where a <c>float</c> exponent stops being exact. An
  /// odd exponent past it keeps the sign of -1, which <c>PowF</c> at the rounded, even exponent would lose.
  /// </summary>
  [TestCase(Exact, 1f)]
  [TestCase(Exact + 1, -1f)]
  [TestCase(-Exact - 1, -1f)]
  [TestCase(int.MaxValue, -1f)]
  [TestCase(int.MinValue, 1f)]
  public void PowIntegerF_OfMinusOne_FollowsTheParityOfTheExponent(int n, float expected) {
    Assert.That(FloatOperations.PowIntegerF(-1f, n), Is.EqualTo(expected));
    Assert.That(FloatOperations.PowInteger(-1.0, n), Is.EqualTo((double)expected));
  }

  /// <summary>
  /// Test design, boundaries: <c>(1 + 2^-23)^n</c>, which neither overflows nor underflows near 2^24, agrees with the
  /// <c>double</c> power within one unit of the last place of <c>float</c> on both paths, and one step of <c>n</c> multiplies it
  /// by the base.
  /// </summary>
  [TestCase(Exact - 1)]
  [TestCase(Exact)]
  [TestCase(Exact + 1)]
  [TestCase(-Exact - 1)]
  public void PowIntegerF_NearTwoToThe24_AgreesWithTheDoublePower(int n) {
    var x = 1f + MathF.Pow(2f, -23f);
    var actual = FloatOperations.PowIntegerF(x, n);
    var reference = (float)FloatOperations.Pow(x, n);
    Assert.That(Math.Abs(BitConverter.SingleToInt32Bits(actual) - BitConverter.SingleToInt32Bits(reference)), Is.LessThanOrEqualTo(1), $"{actual} against {reference}");
    Assert.That(actual, Is.EqualTo(Math.Exp(n * Math.Log(x))).Within(1e-5).Percent);
  }

  /// <summary>Test design, boundaries and equivalence classes: the extremes of the exponent, and a zero, an infinite and a NaN base.</summary>
  [TestCase(2.0, int.MinValue, 0.0)]
  [TestCase(0.5, int.MinValue, double.PositiveInfinity)]
  [TestCase(0.5, int.MaxValue, 0.0)]
  [TestCase(-2.0, int.MaxValue, double.NegativeInfinity)]
  [TestCase(double.NegativeInfinity, 3, double.NegativeInfinity)]
  [TestCase(double.NegativeInfinity, -3, -0.0)]
  [TestCase(double.PositiveInfinity, 0, 1.0)]
  [TestCase(double.NaN, 0, 1.0)]
  [TestCase(double.NaN, 1, double.NaN)]
  [TestCase(0.0, -1, double.PositiveInfinity)]
  [TestCase(-0.0, 0, 1.0)]
  [TestCase(3.0, 4, 81.0)]
  [TestCase(10.0, -2, 0.01)]
  public void PowInteger_IsPowAtTheExponentsValue(double x, int n, double expected) {
    Assert.That(BitConverter.DoubleToInt64Bits(FloatOperations.PowInteger(x, n)), Is.EqualTo(BitConverter.DoubleToInt64Bits(expected)));
    Assert.That(BitConverter.SingleToInt32Bits(FloatOperations.PowIntegerF((float)x, n)), Is.EqualTo(BitConverter.SingleToInt32Bits((float)expected)));
  }

  /// <summary>Test design, error paths: the verifier takes a float and an <c>i32</c> of the result's format, and refuses any other operands.</summary>
  [TestCase("f64", "i32", "f64", true)]
  [TestCase("f32", "i32", "f32", true)]
  [TestCase("f64", "f64", "f64", false)]
  [TestCase("f64", "i64", "f64", false)]
  [TestCase("f32", "i32", "f64", false)]
  [TestCase("i32", "i32", "i32", false)]
  public void ThePowIntegerIntrinsic_IsWellTypedOnlyForAFloatAndAnI32(string @base, string exponent, string result, bool fine) {
    static IrType Of(string name) => name switch { "f64" => IrType.F64, "f32" => IrType.F32, "i64" => IrType.I64, _ => IrType.I32 };
    var x = new IrLocal("x", Of(@base));
    var n = new IrLocal("n", Of(exponent));
    var call = new IrIntrinsic(IrIntrinsicOp.PowInteger, Of(result), [new IrLocalRef(x), new IrLocalRef(n)]);
    var function = new IrFunction("F", true, Of(result), [x, n], [], new IrBlock([new IrReturn(call)]));
    Assert.That(IrVerifier.Verify(new IrModule("Raised", [function])), fine ? Is.Empty : Is.Not.Empty);
  }

}
