using System;
using System.Numerics;

namespace Polypiler.Core.Types.Decimal;

/// <summary>
/// The conversions of <c>netdec</c> from and to <c>f32</c> and <c>f64</c>, converted from dotnet/runtime's
/// <c>Decimal.DecCalc.cs</c> (<c>VarDecFromR4</c>, <c>VarDecFromR8</c>, <c>VarR8FromDec</c>; see
/// THIRD-PARTY-NOTICE.DotNetRuntime.txt). They are not correctly rounded and must not be: a binary value
/// is first rounded in double arithmetic to 7 (<c>f32</c>) or 15 (<c>f64</c>) significant digits, and a
/// decimal becomes a double by one double division. The double operations here are those of the
/// runtime, step for step.
/// </summary>
public static class NetDecimalConversions {

  private const int MaxScale = 28;

  private static readonly double[] _powers = [
    1, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9,
    1e10, 1e11, 1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18, 1e19,
    1e20, 1e21, 1e22, 1e23, 1e24, 1e25, 1e26, 1e27, 1e28
  ];

  /// <summary>
  /// <c>VarDecFromR8</c> or <c>VarDecFromR4</c>: the decimal of a binary value, or <see langword="null"/>
  /// when it overflows (a magnitude of 2^96 or more, an infinity, a NaN).
  /// </summary>
  /// <param name="input">The value; an <c>f32</c> one widened exactly.</param>
  /// <param name="single">Whether it is an <c>f32</c>, which keeps 7 digits instead of 15.</param>
  /// <returns>The sign, the coefficient and the scale.</returns>
  public static NetDecimalFormat.Parts? FromBinary(double input, bool single) {
    var biased = single
      ? (int)((BitConverter.SingleToUInt32Bits((float)input) >> 23) & 0xFF) - 126
      : (int)((BitConverter.DoubleToUInt64Bits(input) >> 52) & 0x7FF) - 1022;
    if (biased < -94)
      return new(false, BigInteger.Zero, 0);
    if (biased > 96)
      return null;

    var negative = input < 0;
    var dbl = Math.Abs(input);
    var digits = single ? 7 : 15;
    var limit = single ? 1E7 : 1E15;
    var power = digits - 1 - ((biased * 19728) >> 16);
    if (power >= 0) {
      if (power > MaxScale)
        power = MaxScale;
      dbl *= _powers[power];
    } else if (power != -1 || dbl >= limit)
      dbl /= _powers[-power];
    else
      power = 0;

    if (dbl < limit / 10 && power < MaxScale) {
      dbl *= 10;
      ++power;
    }

    var mantissa = single ? (BigInteger)(uint)(int)Math.Round(dbl) : (BigInteger)(ulong)(long)Math.Round(dbl);
    if (mantissa.IsZero)
      return new(false, BigInteger.Zero, 0);

    if (power < 0)
      return new(negative, mantissa * BigInteger.Pow(10, -power), 0);

    // Trailing zeros are removed down to scale 0, at most 14 (6 for f32) of them.
    var removable = Math.Min(power, digits - 1);
    foreach (var step in single ? new[] { 4, 2, 1 } : [8, 4, 2, 1]) {
      var divisor = BigInteger.Pow(10, step);
      if (removable >= step && (mantissa % divisor).IsZero) {
        mantissa /= divisor;
        power -= step;
        removable -= step;
      }
    }

    return new(negative, mantissa, power);
  }

  /// <summary>
  /// <c>VarR8FromDec</c>: <c>(lo64 + hi · 2^64) / 10^scale</c> in double arithmetic, the sign bit copied
  /// (−0 stays −0). The low 64 bits convert correctly rounded on every machine; the runtime's own
  /// <c>(double)ulong</c> rounds twice above 2^63 on x64 without AVX-512.
  /// </summary>
  /// <param name="value">The decimal.</param>
  /// <returns>The double.</returns>
  public static double ToDouble(NetDecimalFormat.Parts value) {
    var low = (ulong)(value.Coefficient & ulong.MaxValue);
    var high = (uint)(value.Coefficient >> 64);
    var dbl = (RoundedToDouble(low) + high * 1.8446744073709552e+019) / _powers[value.Scale];
    return value.Negative ? -dbl : dbl;
  }

  /// <summary>An unsigned 64-bit value rounded once to the nearest double, ties to even.</summary>
  /// <remarks>Above 2^63 the value is halved with its lowest bit kept as a sticky bit, converted exactly-signed and doubled.</remarks>
  internal static double RoundedToDouble(ulong value)
    => value <= long.MaxValue ? (long)value : (double)(long)((value >> 1) | (value & 1)) * 2.0;

}
