using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Tests.Types.SoftFloat;

/// <summary>
/// binary16 against the runtime's <see cref="Half"/> (#384), an implementation sharing no code with
/// the software model: all 65 536 patterns widened to binary32 and binary64, and narrowed back from the
/// values that decide a rounding: each pattern, the midpoints to its neighbours and the values one ulp
/// of the wider format either side of them. <see cref="Half"/> rounds to nearest even only.
/// </summary>
[TestFixture]
public sealed class SystemHalfOracleTests {

  private static readonly Binary16Format F16 = Binary16Format.Instance;
  private static readonly BinaryFloatFormat F32 = IeeeBinaryFamily.Binary32;
  private static readonly BinaryFloatFormat F64 = IeeeBinaryFamily.Binary64;
  private static readonly FloatContext Rne = new(RoundingMode.NearestEven);

  private static ushort Bits(Half value) => BitConverter.HalfToUInt16Bits(value);

  private static Half Of(int bits) => BitConverter.UInt16BitsToHalf((ushort)bits);

  [Test, Category("Slow")]
  public void EveryPattern_WidensAsSystemHalfDoes() {
    var failures = new List<string>();
    for (var pattern = 0; pattern < 0x10000; ++pattern) {
      var single = BitConverter.SingleToUInt32Bits((float)Of(pattern));
      var dbl = BitConverter.DoubleToUInt64Bits((double)Of(pattern));
      var toSingle = FloatConversions.Convert(F16, (UInt128)pattern, F32, Rne).Bits;
      var toDouble = FloatConversions.Convert(F16, (UInt128)pattern, F64, Rne).Bits;
      if (!Same(F32, single, toSingle) || !Same(F64, dbl, toDouble))
        failures.Add($"{pattern:X4}: {single:X8} {dbl:X16} != {(uint)toSingle:X8} {(ulong)toDouble:X16}");
    }

    Assert.That(failures, Is.Empty);
  }

  [Test, Category("Slow")]
  public void EveryRoundingDecision_NarrowsAsSystemHalfDoes() {
    var failures = new List<string>();
    var checkedValues = 0;
    for (var pattern = 0; pattern < 0x10000; ++pattern) {
      // The pattern and the midpoint to the next pattern up in magnitude, exactly, in binary64; the
      // midpoint in binary32 is exact too (binary16 has 11 bits, binary32 24).
      var value = (double)Of(pattern);
      var next = (pattern & 0x7FFF) == 0x7BFF ? Math.CopySign(65520.0, value) : (double)Of(pattern + 1);
      if (double.IsNaN(value) || double.IsInfinity(value) || double.IsNaN(next))
        continue;
      var midpoint = (value + next) / 2;
      foreach (var candidate in new[] { value, midpoint, Math.BitDecrement(midpoint), Math.BitIncrement(midpoint) }) {
        ++checkedValues;
        var fromDouble = FloatConversions.Convert(F64, BitConverter.DoubleToUInt64Bits(candidate), F16, Rne).Bits;
        if (!Same(F16, Bits((Half)candidate), fromDouble))
          failures.Add($"{candidate:R} (f64): {Bits((Half)candidate):X4} != {(ushort)fromDouble:X4}");
      }

      var single = (float)midpoint;
      foreach (var candidate in new[] { single, MathF.BitDecrement(single), MathF.BitIncrement(single) }) {
        ++checkedValues;
        var fromSingle = FloatConversions.Convert(F32, BitConverter.SingleToUInt32Bits(candidate), F16, Rne).Bits;
        if (!Same(F16, Bits((Half)candidate), fromSingle))
          failures.Add($"{candidate:R} (f32): {Bits((Half)candidate):X4} != {(ushort)fromSingle:X4}");
      }
    }

    Assert.That(checkedValues, Is.GreaterThan(400_000));
    Assert.That(failures, Is.Empty);
  }

  [Test]
  public void TheNaNsAndInfinities_NarrowAsSystemHalfDoes() {
    foreach (var value in new[] { double.PositiveInfinity, double.NegativeInfinity, double.NaN, -double.NaN, 1e300, -1e300, 1e-300 }) {
      var model = FloatConversions.Convert(F64, BitConverter.DoubleToUInt64Bits(value), F16, Rne).Bits;
      Assert.That(Same(F16, Bits((Half)value), model), Is.True, $"{value:R}");
    }
  }

  // A NaN matches any NaN; the runtime keeps the payload's leading bits as the model does, but the
  // measurement is on values.
  private static bool Same(BinaryFloatFormat format, ulong expected, UInt128 actual)
    => expected == actual || (format.Decode(expected).IsNaN && format.Decode(actual).IsNaN);

}
