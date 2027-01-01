using System;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.IR.Floats;
using Polypiler.Core.Types;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Tests.Types;

/// <summary>
/// IEEE 754 binary16 and binary128 (#384): the rows of the issue's test design that are no TestFloat
/// vector (those are <see cref="SoftFloat.HalfQuadTestFloatTests"/>), the registration, the aliases and
/// the conversion contracts.
/// </summary>
[TestFixture]
public sealed class HalfQuadTests {

  private static readonly Binary16Format F16 = Binary16Format.Instance;
  private static readonly Binary128Format F128 = Binary128Format.Instance;
  private static readonly FloatContext Rne = new(RoundingMode.NearestEven);

  private static UInt128 F128Bits(ulong high, ulong low = 0) => new(high, low);

  private static FloatOutcome Run(string operation, params FloatValue[] operands) => FloatEvaluator.Evaluate(FloatOperation.Parse(operation), operands);

  private static FloatValue F32(string literal) => new("f32", FloatLiteral.Encode(literal, IeeeBinaryFamily.Binary32));

  [Test]
  public void TheFormats_HaveTheInterchangeParameters() {
    Assert.Multiple(() => {
      Assert.That((F16.StorageBits, F16.ExponentBits, F16.FractionBits, F16.Precision, F16.Bias), Is.EqualTo((16, 5, 10, 11, 15)));
      Assert.That((F128.StorageBits, F128.ExponentBits, F128.FractionBits, F128.Precision, F128.Bias), Is.EqualTo((128, 15, 112, 113, 16383)));
      Assert.That(F16.CanonicalNaN, Is.EqualTo((UInt128)0x7E00));
      Assert.That(F128.CanonicalNaN, Is.EqualTo(F128Bits(0x7FFF800000000000)));
      Assert.That(F16.Descriptor.Compute, Is.EqualTo(ComputeClass.Arithmetic));
      Assert.That(F128.Descriptor.Family, Is.EqualTo(TypeFamily.BinaryFloat));
      Assert.That(F128.Descriptor.Parameters["fraction"], Is.EqualTo("112"));
      Assert.That(FloatFormats.Find("f16"), Is.SameAs(F16));
      Assert.That(FloatFormats.Find("f128"), Is.SameAs(F128));
      Assert.That(IeeeHalfQuadFamily.Instance.Parse("f16"), Is.Null, "both spellings are fixed");
      Assert.That(IeeeHalfQuadFamily.Instance.Pattern, Is.EqualTo("f16, f128"));
    });
  }

  [TestCase("csharp", "Half", "f16")]
  [TestCase("rust", "f16", "f16")]
  [TestCase("c", "_Float16", "f16")]
  [TestCase("c", "__float128", "f128")]
  [TestCase("rust", "f128", "f128")]
  public void TheLanguageNames_ResolveToTheFormats(string ns, string name, string spelling) {
    var registry = TypeRegistry.CreateDefault();
    Assert.That(registry.ResolveAlias(ns, name), Is.SameAs(registry.Require(spelling)));
  }

  [TestCase("f16", "f32", Exactness.Exact)]
  [TestCase("f16", "f64", Exactness.Exact)]
  [TestCase("f16", "f128", Exactness.Exact)]
  [TestCase("f32", "f128", Exactness.Exact)]
  [TestCase("f64", "f128", Exactness.Exact)]
  [TestCase("f32", "f16", Exactness.Rounded)]
  [TestCase("f64", "f16", Exactness.Rounded)]
  [TestCase("f128", "f16", Exactness.Rounded)]
  [TestCase("f128", "f32", Exactness.Rounded)]
  [TestCase("f128", "f64", Exactness.Rounded)]
  public void TheConversionContracts_AreRegistered(string from, string to, Exactness exactness) {
    var contract = TypeRegistry.CreateDefault().Conversion(new(from), new(to));
    Assert.That(contract?.Exactness, Is.EqualTo(exactness));
  }

  [Test, Category("Slow")]
  public void EveryExactContract_IsExactOnEveryF16Pattern() {
    // binary16 has 2^16 encodings: each widens exactly into binary32, binary64 and binary128 and back.
    var failures = 0;
    for (var pattern = 0; pattern < 0x10000; ++pattern) {
      var value = F16.Decode((UInt128)pattern);
      foreach (var wide in new BinaryFloatFormat[] { IeeeBinaryFamily.Binary32, IeeeBinaryFamily.Binary64, F128 }) {
        var widened = FloatConversions.Convert(F16, (UInt128)pattern, wide, Rne);
        var back = FloatConversions.Convert(wide, widened.Bits, F16, Rne);
        if (value.IsNaN ? !wide.Decode(widened.Bits).IsNaN : widened.Flags != FloatFlags.None || back.Bits != (UInt128)pattern)
          ++failures;
      }
    }

    Assert.That(failures, Is.Zero);
  }

  // Row 1: the happy path.
  [Test]
  public void OneConvertsToHalf() => Assert.That(Run("FloatConvert.f16[rne]", F32("1.0")).Value.Bits, Is.EqualTo((UInt128)0x3C00));

  // Row 4: the overflow threshold of binary16, 65504 + half an ulp (16). Rounded toward the largest
  // finite value, 65520 does not overflow: rounded with an unbounded exponent it is 65504.
  [TestCase("65519.996", "rne", 0x7BFFu, FloatFlags.Inexact)]
  [TestCase("65520.0", "rne", 0x7C00u, FloatFlags.Overflow | FloatFlags.Inexact)]
  [TestCase("65520.0", "rtz", 0x7BFFu, FloatFlags.Inexact)]
  [TestCase("65520.0", "rna", 0x7C00u, FloatFlags.Overflow | FloatFlags.Inexact)]
  [TestCase("-65520.0", "rup", 0xFBFFu, FloatFlags.Inexact)]
  [TestCase("-65520.0", "rdn", 0xFC00u, FloatFlags.Overflow | FloatFlags.Inexact)]
  [TestCase("65504.0", "rne", 0x7BFFu, FloatFlags.None)]
  public void TheOverflowThreshold_IsHalfAnUlpAboveTheLargestFinite(string literal, string mode, uint bits, FloatFlags flags) {
    var outcome = Run($"FloatConvert.f16[{mode}]", F32(literal));
    Assert.That((outcome.Value.Bits, outcome.Flags), Is.EqualTo(((UInt128)bits, flags)));
  }

  [Test]
  public void TheOverflowThreshold_HoldsForExactValues() {
    Assert.Multiple(() => {
      // 65520 − 2^-20 rounds down, 65520 itself ties to the even infinity.
      Assert.That(F16.Encode(ExactFloat.Of(false, (BigInteger)65520 * (1 << 20) - 1, -20), Rne).Bits, Is.EqualTo((UInt128)0x7BFF));
      Assert.That(F16.Encode(ExactFloat.OfInteger(65520), Rne).Bits, Is.EqualTo((UInt128)0x7C00));
      Assert.That(F16.MaxFinite(false), Is.EqualTo((UInt128)0x7BFF));
    });
  }

  // Row 5: the subnormal range of binary16; tininess after rounding. The binary32 nearest to
  // 5.9604645e-8 is 2^-24 itself, so that conversion is exact.
  [TestCase("2^-24", 0x0001u, FloatFlags.None)]
  [TestCase("2^-25", 0x0000u, FloatFlags.Underflow | FloatFlags.Inexact)]
  [TestCase("5.9604645e-8", 0x0001u, FloatFlags.None)]
  [TestCase("2.9802322e-8", 0x0000u, FloatFlags.Underflow | FloatFlags.Inexact)]
  [TestCase("2^-14", 0x0400u, FloatFlags.None)]
  public void TheSubnormalRange_RoundsToEven(string literal, uint bits, FloatFlags flags) {
    var outcome = Run("FloatConvert.f16[rne]", F32(literal));
    Assert.That((outcome.Value.Bits, outcome.Flags), Is.EqualTo(((UInt128)bits, flags)));
  }

  [Test]
  public void JustAboveTheTie_RoundsUpToTheSmallestSubnormal() {
    // 2^-25 plus one ulp of binary32 there (2^-48), and plus one ulp of binary64 (2^-77).
    var f32 = new FloatValue("f32", (UInt128)(BitConverter.SingleToUInt32Bits(MathF.Pow(2, -25)) + 1));
    var f64 = new FloatValue("f64", (UInt128)(BitConverter.DoubleToUInt64Bits(Math.Pow(2, -25)) + 1));
    Assert.Multiple(() => {
      Assert.That(Run("FloatConvert.f16[rne]", f32).Value.Bits, Is.EqualTo((UInt128)0x0001));
      Assert.That(Run("FloatConvert.f16[rne]", f64).Value.Bits, Is.EqualTo((UInt128)0x0001));
      Assert.That(F16.Encode(ExactFloat.Of(false, (BigInteger.One << 100) + 1, -125), Rne).Bits, Is.EqualTo((UInt128)0x0001));
    });
  }

  [Test]
  public void TininessIsDetectedAfterRounding() {
    // The largest subnormal plus 3/4 ulp rounds to the smallest normal 2^-14: tiny before rounding only, so no underflow.
    var result = F16.Encode(ExactFloat.Of(false, (BigInteger)0x3FF * 4 + 3, -26), Rne);
    Assert.That((result.Bits, result.Flags), Is.EqualTo(((UInt128)0x0400, FloatFlags.Inexact)));
  }

  // Row 6: the extremes of binary128.
  [Test]
  public void TheExtremesOfBinary128_DecodeExactly() {
    var largest = F128.Decode(F128Bits(0x7FFEFFFFFFFFFFFF, ulong.MaxValue));
    var smallest = F128.Decode(F128Bits(0, 1));
    Assert.Multiple(() => {
      Assert.That(largest.Fraction(), Is.EqualTo(((BigInteger.One << 113) - 1 << (16383 - 112), BigInteger.One)));
      Assert.That(F128.MaxFinite(false), Is.EqualTo(F128Bits(0x7FFEFFFFFFFFFFFF, ulong.MaxValue)));
      Assert.That(smallest.Fraction(), Is.EqualTo((BigInteger.One, BigInteger.One << 16494)));
      Assert.That(F128.Encode(largest, Rne).Bits, Is.EqualTo(F128Bits(0x7FFEFFFFFFFFFFFF, ulong.MaxValue)));
      Assert.That(F128.Encode(smallest, Rne).Bits, Is.EqualTo(F128Bits(0, 1)));
      // Half of the smallest subnormal ties to zero, just above it to the smallest subnormal.
      Assert.That(F128.Encode(ExactFloat.Of(false, BigInteger.One, -16495), Rne).Bits, Is.EqualTo(UInt128.Zero));
      Assert.That(F128.Encode(ExactFloat.Of(false, 3, -16496), Rne).Bits, Is.EqualTo(F128Bits(0, 1)));
    });
  }

  [Test]
  public void TheLargestFiniteOfBinary128_OverflowsAboveHalfAnUlp() {
    var max = F128Bits(0x7FFEFFFFFFFFFFFF, ulong.MaxValue);
    var ulp = F128Bits(0x7F8E000000000000); // 2^(16383 - 112) = 2^16271
    Assert.Multiple(() => {
      var sum = F128.Add(max, ulp, Rne);
      Assert.That((sum.Bits, sum.Flags), Is.EqualTo((F128.Infinity(false), FloatFlags.Overflow | FloatFlags.Inexact)));
      Assert.That(F128.Add(max, ulp, new(RoundingMode.TowardZero)).Bits, Is.EqualTo(max));
      Assert.That(F128.Multiply(F128.Negate(max), F128Bits(0x4000000000000000), new(RoundingMode.Up)).Bits, Is.EqualTo(F128.Negate(max)));
    });
  }

  [TestCase("rne", 0x0000000000000000ul, FloatFlags.Inexact)]
  [TestCase("rtz", 0x0000000000000000ul, FloatFlags.Inexact)]
  [TestCase("rup", 0x0000000000000001ul, FloatFlags.Inexact)]
  [TestCase("rna", 0x0000000000000001ul, FloatFlags.Inexact)]
  public void TwoToThe113PlusOne_FromU128_RoundsAtTheHalfwayPoint(string mode, ulong low, FloatFlags flags) {
    // 2^113 + 1 needs 114 bits: it lies halfway between 2^113 and 2^113 + 2.
    var outcome = Run($"IntToFloat.f128[{mode}]", FloatValue.OfInteger("u128", (BigInteger.One << 113) + 1));
    Assert.That((outcome.Value.Bits, outcome.Flags), Is.EqualTo((F128Bits(0x4070000000000000, low), flags)));
  }

  [Test]
  public void TwoToThe113MinusOne_FromU128_IsExact() {
    var outcome = Run("IntToFloat.f128[rne]", FloatValue.OfInteger("u128", (BigInteger.One << 113) - 1));
    Assert.That((outcome.Value.Bits, outcome.Flags), Is.EqualTo((F128Bits(0x406FFFFFFFFFFFFF, ulong.MaxValue), FloatFlags.None)));
    Assert.That(Run("FloatToInt.u128[rtz, sat]", outcome.Value).Value.Integer(), Is.EqualTo((BigInteger.One << 113) - 1));
  }

  [Test]
  public void OneThirdInBinary128_IsCorrectlyRounded() {
    var one = new FloatValue("f128", FloatLiteral.Encode("1.0", F128));
    var three = new FloatValue("f128", FloatLiteral.Encode("3.0", F128));
    Assert.Multiple(() => {
      Assert.That(Run("FDiv.f128[rne]", one, three).Value.Bits, Is.EqualTo(F128Bits(0x3FFD555555555555, 0x5555555555555555)));
      Assert.That(Run("FDiv.f128[rup]", one, three).Value.Bits, Is.EqualTo(F128Bits(0x3FFD555555555555, 0x5555555555555556)));
    });
  }

  // Row 7: a NaN payload keeps its leading bits across widths (IEEE 754-2019 §6.2.3).
  [Test]
  public void ANaNPayload_IsLeftAlignedInTheWiderFormat() {
    const ulong payload = 0x155;
    var quiet = new FloatValue("f16", 0x7C00 | 0x200 | payload);
    var signaling = new FloatValue("f16", 0x7C00 | payload);
    var expected = F128Bits(0x7FFF800000000000) | ((UInt128)payload << 102);
    Assert.Multiple(() => {
      var widened = Run("FloatConvert.f128[rne]", quiet);
      Assert.That((widened.Value.Bits, widened.Flags), Is.EqualTo((expected, FloatFlags.None)));
      var quieted = Run("FloatConvert.f128[rne]", signaling);
      Assert.That((quieted.Value.Bits, quieted.Flags), Is.EqualTo((expected, FloatFlags.Invalid)));
      Assert.That(Run("FloatConvert.f16[rne]", widened.Value).Value.Bits, Is.EqualTo(quiet.Bits), "the payload survives the way back");
      Assert.That(Run("FloatConvert.f16[rne]", new FloatValue("f128", F128Bits(0xFFFF800000000000, 1))).Value.Bits, Is.EqualTo((UInt128)0xFE00), "low payload bits are cut off");
    });
  }

  // Row 8.
  [Test]
  public void MixingHalfAndSingle_IsRejected() {
    var problem = FloatEvaluator.Verify(FloatOperation.Parse("FAdd.f32[rne]"), ["f16", "f32"]);
    Assert.That(problem?.Code, Is.EqualTo("PLY0138"));
    Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("FMul.f128[rne]"), ["f128", "f64"])?.Code, Is.EqualTo("PLY0138"));
    Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("FMul.f128[rne]"), ["f128", "f128"]), Is.Null);
  }

  // Row 9. ADR 0002 gives FloatToInt with a rounding mode alone the policy "sentinel MIN", so the
  // contract that is missing is the one with neither a mode nor a range policy.
  [Test]
  public void FloatToIntWithoutAContract_IsRejected() {
    Assert.Multiple(() => {
      Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("FloatToInt.i32"), ["f128"])?.Code, Is.EqualTo("PLY0141"));
      Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("FloatConvert.f16"), ["f128"])?.Code, Is.EqualTo("PLY0141"));
      Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("FloatBits.i32"), ["f16"])?.Code, Is.EqualTo("PLY0141"));
      Assert.That(FloatEvaluator.Verify(FloatOperation.Parse("FloatBits.i128"), ["f128"]), Is.Null);
      var huge = new FloatValue("f128", F128Bits(0x7FFEFFFFFFFFFFFF, ulong.MaxValue));
      Assert.That(Run("FloatToInt.i32[rtz]", huge).Value.Integer(), Is.EqualTo((BigInteger)int.MinValue), "a mode alone is the sentinel MIN");
      Assert.That(Run("FloatToInt.i32[rtz, sat]", huge).Value.Integer(), Is.EqualTo((BigInteger)int.MaxValue));
    });
  }

  [Test]
  public void TheArithmeticOfBothFormats_RunsThroughTheEvaluator() {
    var half = (UInt128)0x3800; // 0.5
    var a = new FloatValue("f16", 0x3C00);
    var b = new FloatValue("f16", half);
    Assert.Multiple(() => {
      Assert.That(Run("FAdd.f16[rne]", a, b).Value.Bits, Is.EqualTo((UInt128)0x3E00));
      Assert.That(Run("FSub.f16[rne]", a, b).Value.Bits, Is.EqualTo(half));
      Assert.That(Run("FMul.f16[rne]", a, b).Value.Bits, Is.EqualTo(half));
      Assert.That(Run("FRem.f16[rne]", a, b).Value.Bits, Is.EqualTo(UInt128.Zero));
      Assert.That(Run("FNeg.f16", a).Value.Bits, Is.EqualTo((UInt128)0xBC00));
      Assert.That(Run("FAbs.f128", new FloatValue("f128", F128Bits(0xBFFF000000000000))).Value.Bits, Is.EqualTo(F128Bits(0x3FFF000000000000)));
      Assert.That(Run("FCmp.olt.f16", b, a).Value.Bits, Is.EqualTo(UInt128.One));
      Assert.That(Run("FloatToInt.i64[rne, sat]", new FloatValue("f16", 0x7BFF)).Value.Integer(), Is.EqualTo((BigInteger)65504));
      Assert.That(Run("FloatBits.i16", a).Value.Bits, Is.EqualTo((UInt128)0x3C00));
      Assert.That(Run("BitsToFloat.f128", new FloatValue("i128", F128Bits(0x3FFF000000000000))).Value.Type, Is.EqualTo("f128"));
    });
  }

  [Test]
  public void TheSpecValues_AreTheFormatsOwn() {
    // spec/types/float/f16.yaml and f128.yaml list values by their bits; a few of them here.
    Assert.Multiple(() => {
      Assert.That(F16.Decode(0x3555).Fraction(), Is.EqualTo(((BigInteger)1365, (BigInteger)4096)));
      Assert.That(F16.Decode(0x0001).Fraction(), Is.EqualTo((BigInteger.One, BigInteger.One << 24)));
      Assert.That(F128.Decode(F128Bits(0x4070000000000000)).Fraction(), Is.EqualTo((BigInteger.One << 113, BigInteger.One)));
      Assert.That(new[] { F16.Infinity(true), F128.Infinity(false) }, Is.EqualTo(new[] { (UInt128)0xFC00, F128Bits(0x7FFF000000000000) }));
    });
  }

}
