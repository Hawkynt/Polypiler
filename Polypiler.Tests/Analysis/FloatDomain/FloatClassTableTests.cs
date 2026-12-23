using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis.FloatDomain;

namespace Polypiler.Tests.Analysis;

/// <summary>
/// The class tables of <see cref="FloatTransfer"/> held against every pair of numbers of an 8-bit binary
/// format (1 sign bit, 4 exponent bits with bias 7, 3 fraction bits; subnormals, both zeros, both
/// infinities and NaNs), its arithmetic rounded to nearest, ties to even, from the exact result.
/// </summary>
[TestFixture]
public sealed class FloatClassTableTests {

  /// <summary>The 8-bit format: decoding, rounding to it, and its classes.</summary>
  private static class Mini {

    /// <summary>Every bit pattern, decoded.</summary>
    public static readonly double[] Values = [.. Enumerable.Range(0, 256).Select(bits => Decode((byte)bits))];

    /// <summary>The positive finite numbers and, past the largest, 2^8 standing for the infinity: what a positive result rounds to.</summary>
    private static readonly (double Value, int Bits)[] _positive = [.. Enumerable.Range(0, 0x78).Select(bits => (Decode((byte)bits), bits)).Append((256.0, 0x78))];

    public static double Decode(byte bits) {
      var negative = (bits & 0x80) != 0;
      var exponent = (bits >> 3) & 0xF;
      var fraction = bits & 7;
      var magnitude = exponent == 15 ? fraction == 0 ? double.PositiveInfinity : double.NaN
        : exponent == 0 ? fraction / 8.0 * Math.Pow(2, -6)
        : (1 + fraction / 8.0) * Math.Pow(2, exponent - 7);
      return negative ? -magnitude : magnitude;
    }

    /// <summary>The number of the format nearest to an exact value, ties to the even pattern, past the largest to the infinity, the sign kept on a zero.</summary>
    public static double Round(double exact) {
      if (double.IsNaN(exact) || double.IsInfinity(exact))
        return exact;

      var magnitude = Math.Abs(exact);
      var best = _positive[0];
      foreach (var candidate in _positive) {
        var (distance, bestDistance) = (Math.Abs(candidate.Value - magnitude), Math.Abs(best.Value - magnitude));
        if (distance < bestDistance || (distance == bestDistance && (candidate.Bits & 1) == 0 && (best.Bits & 1) != 0))
          best = candidate;
      }

      var rounded = best.Value == 256 ? double.PositiveInfinity : best.Value;
      return double.IsNegative(exact) ? -rounded : rounded;
    }

    public static FloatClass Class(double value) => FloatClasses.Of(value, value != 0 && double.IsFinite(value) && Math.Abs(value) < Math.Pow(2, -6));

  }

  private static int Check(Func<double, double, double> operation, Func<FloatClass, FloatClass, FloatClass> table, List<string> failures, string name) {
    var checks = 0;
    foreach (var a in Mini.Values)
      foreach (var b in Mini.Values) {
        var result = Mini.Round(operation(a, b));
        var expected = table(Mini.Class(a), Mini.Class(b));
        if ((Mini.Class(result) & ~expected) != 0)
          failures.Add($"{name}({a}, {b}) = {result}, a {Mini.Class(result)}, not in {expected}");

        ++checks;
      }

    return checks;
  }

  [Test]
  public void TheModel_HasTheClassesOfItsFormat() {
    var classes = Mini.Values.Select(Mini.Class).ToList();
    Assert.Multiple(() => {
      Assert.That(classes.Count(cls => cls == FloatClass.NaN), Is.EqualTo(14));
      Assert.That(classes.Count(cls => cls == FloatClass.PosSubnormal), Is.EqualTo(7));
      Assert.That(classes.Count(cls => cls == FloatClass.PosNormal), Is.EqualTo(14 * 8));
      Assert.That(Mini.Values.Where(double.IsFinite).Max(), Is.EqualTo(240));
      Assert.That(Mini.Round(248), Is.EqualTo(double.PositiveInfinity));
      Assert.That(Mini.Round(247.9), Is.EqualTo(240));
      Assert.That(Mini.Round(-Math.Pow(2, -10)), Is.EqualTo(-0.0).And.Matches<double>(double.IsNegative));
      Assert.That(Mini.Round(Math.Pow(2, -9) * 1.5), Is.EqualTo(Math.Pow(2, -8)));
    });
  }

  /// <summary>Every class of the sum, difference, product and quotient of every pair of the 256 numbers is one its table lists.</summary>
  [Test]
  public void TheArithmeticTables_HoldForEveryPairOfAnEightBitFormat() {
    var failures = new List<string>();
    var checks = Check((a, b) => a + b, FloatTransfer.AddClasses, failures, "add")
      + Check((a, b) => a - b, FloatTransfer.SubtractClasses, failures, "sub")
      + Check((a, b) => a * b, FloatTransfer.MultiplyClasses, failures, "mul")
      + Check((a, b) => a / b, FloatTransfer.DivideClasses, failures, "div")
      + Check((a, b) => a % b, FloatTransfer.RemainderClasses, failures, "rem");

    Assert.That((checks, failures.Take(10)), Is.EqualTo((5 * 65536, Enumerable.Empty<string>())));
  }

  /// <summary>The squares, square roots and integral roundings of every number.</summary>
  [Test]
  public void TheUnaryTables_HoldForEveryNumberOfAnEightBitFormat() {
    var failures = new List<string>();
    foreach (var a in Mini.Values) {
      var cls = Mini.Class(a);
      void Expect(string name, double result, FloatClass allowed) {
        if ((Mini.Class(Mini.Round(result)) & ~allowed) != 0)
          failures.Add($"{name}({a}) = {Mini.Round(result)}, not in {allowed}");
      }

      Expect("square", a * a, FloatTransfer.SquareClasses(cls));
      Expect("sqrt", Math.Sqrt(a), FloatTransfer.SqrtClasses(cls));
      foreach (var round in new Func<double, double>[] { Math.Floor, Math.Ceiling, Math.Truncate, Math.Round, value => Math.Round(value, MidpointRounding.AwayFromZero), Polypiler.Core.IR.IrOperators.RoundHalfUp })
        Expect("round", round(a), FloatTransfer.RoundClasses(cls));
      Expect("negate", -a, FloatClasses.Negate(cls));
      Expect("abs", Math.Abs(a), FloatClasses.Magnitude(cls));
    }

    Assert.That(failures.Take(10), Is.Empty);
  }

  /// <summary>The tables are not merely sound but list no class the format never produces for the special pairs of the issue.</summary>
  [TestCase(FloatClass.PosInfinity, FloatClass.NegInfinity, "add", FloatClass.NaN)]
  [TestCase(FloatClass.PosZero, FloatClass.PosInfinity, "mul", FloatClass.NaN)]
  [TestCase(FloatClass.PosZero, FloatClass.NegZero, "div", FloatClass.NaN)]
  [TestCase(FloatClass.PosNormal, FloatClass.PosZero, "div", FloatClass.PosInfinity)]
  [TestCase(FloatClass.NegNormal, FloatClass.PosZero, "div", FloatClass.NegInfinity)]
  [TestCase(FloatClass.NegZero, FloatClass.NegZero, "add", FloatClass.NegZero)]
  [TestCase(FloatClass.NegZero, FloatClass.PosZero, "add", FloatClass.PosZero)]
  [TestCase(FloatClass.NegNormal, FloatClass.PosZero, "mul", FloatClass.NegZero)]
  public void TheSpecialPairs_HaveTheirOneClass(FloatClass left, FloatClass right, string op, FloatClass expected) {
    var result = op switch {
      "add" => FloatTransfer.AddClasses(left, right),
      "mul" => FloatTransfer.MultiplyClasses(left, right),
      _ => FloatTransfer.DivideClasses(left, right)
    };
    Assert.That(result, Is.EqualTo(expected));
  }

  [Test]
  public void TheSquareRootOfANegativeNumber_IsANaN_AndOfNegativeZeroNegativeZero() {
    Assert.That(FloatTransfer.SqrtClasses(FloatClass.NegNormal | FloatClass.NegZero), Is.EqualTo(FloatClass.NaN | FloatClass.NegZero));
    Assert.That(FloatTransfer.RoundClasses(FloatClass.NegNormal), Is.EqualTo(FloatClass.NegNormal | FloatClass.NegZero));
  }

}
