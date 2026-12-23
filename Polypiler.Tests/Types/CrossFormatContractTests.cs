using System;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Types;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Tests.Types;

/// <summary>
/// The conversion contracts between formats of different numeric-format issues: f80 (#131) with f16 and
/// f128 (#384). Widening is exact, narrowing rounds once.
/// </summary>
[TestFixture]
public sealed class CrossFormatContractTests {

  private static readonly FloatContext Even = new(RoundingMode.NearestEven, NanPolicy.Propagate, RangePolicy.Ieee);

  [TestCase("f16", "f80", Exactness.Exact)]
  [TestCase("f80", "f16", Exactness.Rounded)]
  [TestCase("f80", "f128", Exactness.Exact)]
  [TestCase("f128", "f80", Exactness.Rounded)]
  public void TheContractIsRegistered(string from, string to, Exactness exactness)
    => Assert.That(TypeRegistry.CreateDefault().RequireConversion(new(from), new(to)).Exactness, Is.EqualTo(exactness));

  [TestCase("65504")]
  [TestCase("-0.000000059604644775390625")]
  [TestCase("1.0009765625")]
  public void F16_WidensExactlyIntoF80_AndBack(string value) {
    var (f16, f80) = (FloatFormats.Require("f16"), FloatFormats.Require("f80"));
    var bits = FloatLiteral.Encode(value, f16);
    var wide = FloatConversions.Convert(f16, bits, f80, Even);
    Assert.That(wide.Flags, Is.EqualTo(FloatFlags.None));
    Assert.That(FloatConversions.Convert(f80, wide.Bits, f16, Even), Is.EqualTo(new FloatResult(bits)));
  }

  [Test]
  public void F80_WidensExactlyIntoF128_AndF128RoundsOnceIntoF80() {
    var (f80, f128) = (FloatFormats.Require("f80"), FloatFormats.Require("f128"));
    var onePlusUlp = ExactFloat.Of(false, (BigInteger.One << 63) + 1, -63);
    var bits = f80.Encode(onePlusUlp, Even).Bits;
    var wide = FloatConversions.Convert(f80, bits, f128, Even);
    Assert.That(wide.Flags, Is.EqualTo(FloatFlags.None));
    var (wn, wd) = f128.Decode(wide.Bits).Fraction();
    var (nn, nd) = f80.Decode(bits).Fraction();
    Assert.That(wn * nd, Is.EqualTo(nn * wd), "the same value");
    Assert.That(FloatConversions.Convert(f128, wide.Bits, f80, Even), Is.EqualTo(new FloatResult(bits)));

    // 1 + 2^-64 lies halfway between 1 and 1 + 2^-63: it rounds to the even neighbour, 1.
    var half = f128.Encode(ExactFloat.Of(false, (BigInteger.One << 64) + 1, -64), Even).Bits;
    var narrowed = FloatConversions.Convert(f128, half, f80, Even);
    Assert.That(narrowed.Flags, Is.EqualTo(FloatFlags.Inexact));
    Assert.That(narrowed.Bits, Is.EqualTo(FloatLiteral.Encode("1", f80)));
  }

}
