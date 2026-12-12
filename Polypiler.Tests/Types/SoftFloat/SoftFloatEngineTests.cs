using System;
using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.IR.Floats;
using Polypiler.Core.Types;
using Polypiler.Core.Types.SoftFloat;
using Polypiler.Core.Verification.Generators;

namespace Polypiler.Tests.Types.SoftFloat;

/// <summary>
/// The shared software model of the float formats: the generic binary engine at binary32 and binary64
/// against the host's IEEE hardware in round-to-nearest-even, which is an oracle sharing no code with
/// it, and the float operations of #116 and #117 on the examples of those issues.
/// </summary>
[TestFixture]
public sealed class SoftFloatEngineTests {

  private static readonly BinaryFloatFormat F32 = IeeeBinaryFamily.Binary32;
  private static readonly BinaryFloatFormat F64 = IeeeBinaryFamily.Binary64;
  private static readonly FloatContext Rne = new(RoundingMode.NearestEven);

  private static bool SameFloat(UInt128 expected, UInt128 actual, BinaryFloatFormat format)
    => expected == actual || (format.Decode(expected).IsNaN && format.Decode(actual).IsNaN);

  private static IEnumerable<ulong> Patterns(int width, ulong seed) {
    var random = new SeededRandom(seed);
    for (var index = 0; index < 4000; ++index) {
      var value = random.NextUInt64();
      // Every other operand near 1, so that sums and differences cancel and round.
      yield return width == 32 ? (index % 2 == 0 ? value & 0xFFFFFFFF : 0x3F000000 | (value & 0x00FFFFFF) | ((value >> 32) & 0x80000000)) : value;
    }
  }

  [TestCase("add")]
  [TestCase("sub")]
  [TestCase("mul")]
  [TestCase("div")]
  [TestCase("rem")]
  [TestCase("sqrt")]
  [TestCase("fma")]
  public void Binary64_AgreesWithTheHardware(string operation) {
    using var a = Patterns(64, 1).GetEnumerator();
    using var b = Patterns(64, 2).GetEnumerator();
    using var c = Patterns(64, 3).GetEnumerator();
    var failures = new List<string>();
    while (a.MoveNext() && b.MoveNext() && c.MoveNext()) {
      var (x, y, z) = (BitConverter.UInt64BitsToDouble(a.Current), BitConverter.UInt64BitsToDouble(b.Current), BitConverter.UInt64BitsToDouble(c.Current));
      var (expected, actual) = operation switch {
        "add" => (x + y, F64.Add(a.Current, b.Current, Rne)),
        "sub" => (x - y, F64.Subtract(a.Current, b.Current, Rne)),
        "mul" => (x * y, F64.Multiply(a.Current, b.Current, Rne)),
        "div" => (x / y, F64.Divide(a.Current, b.Current, Rne)),
        "rem" => (x % y, F64.Remainder(a.Current, b.Current, Rne)),
        "sqrt" => (Math.Sqrt(x), F64.SquareRoot(a.Current, Rne)),
        _ => (Math.FusedMultiplyAdd(x, y, z), F64.MultiplyAdd(a.Current, b.Current, c.Current, Rne))
      };
      if (!SameFloat(BitConverter.DoubleToUInt64Bits(expected), actual.Bits, F64))
        failures.Add($"{a.Current:X16} {b.Current:X16}: {BitConverter.DoubleToUInt64Bits(expected):X16} != {(ulong)actual.Bits:X16}");
    }

    Assert.That(failures, Is.Empty);
  }

  [TestCase("add")]
  [TestCase("mul")]
  [TestCase("div")]
  [TestCase("sqrt")]
  public void Binary32_AgreesWithTheHardware(string operation) {
    using var a = Patterns(32, 4).GetEnumerator();
    using var b = Patterns(32, 5).GetEnumerator();
    var failures = new List<string>();
    while (a.MoveNext() && b.MoveNext()) {
      var (x, y) = (BitConverter.UInt32BitsToSingle((uint)a.Current), BitConverter.UInt32BitsToSingle((uint)b.Current));
      var (expected, actual) = operation switch {
        "add" => (x + y, F32.Add(a.Current, b.Current, Rne)),
        "mul" => (x * y, F32.Multiply(a.Current, b.Current, Rne)),
        "div" => (x / y, F32.Divide(a.Current, b.Current, Rne)),
        _ => (MathF.Sqrt(x), F32.SquareRoot(a.Current, Rne))
      };
      if (!SameFloat(BitConverter.SingleToUInt32Bits(expected), actual.Bits, F32))
        failures.Add($"{a.Current:X8} {b.Current:X8}: {BitConverter.SingleToUInt32Bits(expected):X8} != {(uint)actual.Bits:X8}");
    }

    Assert.That(failures, Is.Empty);
  }

  [Test]
  public void Narrowing_AgreesWithTheHardware() {
    var failures = new List<string>();
    foreach (var bits in Patterns(64, 6)) {
      var expected = BitConverter.SingleToUInt32Bits((float)BitConverter.UInt64BitsToDouble(bits));
      var actual = FloatConversions.Convert(F64, bits, F32, Rne).Bits;
      if (!SameFloat(expected, actual, F32))
        failures.Add($"{bits:X16}: {expected:X8} != {(uint)actual:X8}");
    }

    Assert.That(failures, Is.Empty);
  }

  [TestCase("FAdd.f64[rne]", "0.1", "0.2", "0x3FD3333333333334")]
  [TestCase("FAdd.f32[rne]", "0.1", "0.2", "0x3E99999A")]
  [TestCase("FDiv.f64[rne]", "1.0", "3.0", "0x3FD5555555555555")]
  [TestCase("FDiv.f64[rup]", "1.0", "3.0", "0x3FD5555555555556")]
  [TestCase("FDiv.f64[rdn]", "-1.0", "3.0", "0xBFD5555555555556")]
  [TestCase("FRem.f64[rne]", "-5.5", "2.0", "0xBFF8000000000000")]
  [TestCase("FDiv.f64[rne]", "1.0", "0.0", "0x7FF0000000000000")]
  [TestCase("FDiv.f64[rne]", "0.0", "0.0", "0x7FF8000000000000")]
  public void Arithmetic_IsCorrectlyRounded_InTheStatedMode(string text, string a, string b, string bits) {
    var operation = FloatOperation.Parse(text);
    var format = FloatFormats.Require(operation.Type);
    var outcome = FloatEvaluator.Evaluate(operation, [new(operation.Type, FloatLiteral.Encode(a, format)), new(operation.Type, FloatLiteral.Encode(b, format))], NanPolicy.Canonical);
    Assert.That(outcome.Value.Bits, Is.EqualTo(FloatLiteral.Bits(bits)));
  }

  [TestCase("oeq", "NaN", "NaN", false)]
  [TestCase("une", "NaN", "NaN", true)]
  [TestCase("olt", "NaN", "1.0", false)]
  [TestCase("uno", "NaN", "1.0", true)]
  [TestCase("oeq", "-0.0", "0.0", true)]
  [TestCase("ole", "1.0", "2.0", true)]
  [TestCase("ugt", "1.0", "2.0", false)]
  public void Comparisons_FollowIeee(string predicate, string a, string b, bool truth) {
    var operation = FloatOperation.Parse($"FCmp.{predicate}.f64");
    var outcome = FloatEvaluator.Evaluate(operation, [new("f64", FloatLiteral.Encode(a, F64)), new("f64", FloatLiteral.Encode(b, F64))]);
    Assert.That(outcome.Value, Is.EqualTo(FloatValue.Of(truth)));
  }

  [Test]
  public void ATrapLabel_RaisesInsteadOfInfinity() {
    var outcome = FloatEvaluator.Evaluate(FloatOperation.Parse("FDiv.f64[rne, trap DivideByZero]"), [new("f64", FloatLiteral.Encode("1.0", F64)), new("f64", 0)]);
    Assert.That(outcome.Trap, Is.EqualTo("DivideByZero"));
  }

  [Test]
  public void MixedFormats_AreRejected() {
    var problem = FloatEvaluator.Verify(FloatOperation.Parse("FAdd.f64[rne]"), ["f64", "f32"]);
    Assert.That(problem?.Code, Is.EqualTo("PLY0138"));
  }

  [TestCase("i32", "sat, nan=0", "3000000000.0", "2147483647")]
  [TestCase("i32", "sat, nan=0", "NaN", "0")]
  [TestCase("i32", "wrap", "3000000000.0", "-1294967296")]
  [TestCase("i32", "wrap", "4294967301.0", "5")]
  [TestCase("u32", "wrap", "-1.0", "4294967295")]
  [TestCase("i32", "trap Overflow", "3000000000.0", "trap Overflow")]
  [TestCase("i32", "trap Overflow", "-1.5", "-1")]
  [TestCase("i32", "trap OverflowError, nan=trap ValueError", "NaN", "trap ValueError")]
  [TestCase("i32", "sentinel -2147483648", "3000000000.0", "-2147483648")]
  [TestCase("u8", "sat, nan=0", "-3.7", "0")]
  public void FloatToInt_FollowsItsRangePolicy(string type, string policy, string value, string expected) {
    var outcome = FloatEvaluator.Evaluate(FloatOperation.Parse($"FloatToInt.{type}[rtz, {policy}]"), [new("f64", FloatLiteral.Encode(value, F64))]);
    Assert.That(outcome.Trap is { } trap ? "trap " + trap : outcome.Value.Integer().ToString(), Is.EqualTo(expected));
  }

  [TestCase("rne", 16777217, "16777216")]
  [TestCase("rne", 16777219, "16777220")]
  [TestCase("rup", 16777217, "16777218")]
  public void IntToFloat_RoundsToTheFormat(string mode, int value, string expected) {
    var outcome = FloatEvaluator.Evaluate(FloatOperation.Parse($"IntToFloat.f32[{mode}]"), [FloatValue.OfInteger("i32", value)]);
    Assert.That(outcome.Value.Bits, Is.EqualTo(FloatLiteral.Encode(expected, F32)));
  }

  [TestCase("rne", "0x7F800000")]
  [TestCase("rtz", "0x7F7FFFFF")]
  public void Narrowing_OverflowsByMode(string mode, string bits) {
    var outcome = FloatEvaluator.Evaluate(FloatOperation.Parse($"FloatConvert.f32[{mode}]"), [new("f64", FloatLiteral.Encode("1e39", F64))]);
    Assert.That(outcome.Value.Bits, Is.EqualTo(FloatLiteral.Bits(bits)));
  }

  [TestCase("FloatToInt.i32", "f64", "PLY0141")]
  [TestCase("FloatConvert.f32", "f64", "PLY0141")]
  [TestCase("FloatBits.u32", "f64", "PLY0141")]
  [TestCase("FloatBits.u64", "f64", null)]
  [TestCase("FAdd.q99[rne]", "q99", "PLY0200")]
  public void Conversions_NeedTheirContract(string text, string operand, string? code)
    => Assert.That(FloatEvaluator.Verify(FloatOperation.Parse(text), [operand])?.Code, Is.EqualTo(code));

  [Test]
  public void TheRegistry_ResolvesTheBinaryFormats() {
    var registry = TypeRegistry.CreateDefault();
    Assert.Multiple(() => {
      Assert.That(registry.Require("f32").Family, Is.EqualTo(TypeFamily.BinaryFloat));
      Assert.That(registry.RequireConversion(new("f32"), new("f64")).Exactness, Is.EqualTo(Exactness.Exact));
    });
  }

  [TestCase("1.0", 10, "10", -1)]
  [TestCase("-118.625", 10, "118625", -3)]
  [TestCase("5.9604645e-8", 10, "59604645", -15)]
  [TestCase("2^-60", 2, "1", -60)]
  public void Literals_AreReadExactly(string text, int radix, string coefficient, int exponent) {
    var value = FloatLiteral.Parse(text);
    Assert.That((value.Radix, value.Coefficient, value.Exponent), Is.EqualTo((radix, BigInteger.Parse(coefficient), exponent)));
  }

  [Test]
  public void ExactRounding_DetectsTininessAfterRounding() {
    // 0x1.FFFFFFp-127 in binary32: tiny before rounding, rounds up to the smallest normal.
    var rounded = ExactRounding.Round(false, (BigInteger.One << 25) - 1, BigInteger.One << (24 + 127), 2, 24, -149, 127, RoundingMode.NearestEven);
    Assert.That((rounded.TinyBeforeRounding, rounded.TinyAfterRounding, rounded.Inexact), Is.EqualTo((true, false, true)));
  }

}
