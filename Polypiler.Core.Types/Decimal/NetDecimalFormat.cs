using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Core.Types.Decimal;

/// <summary>
/// <c>netdec</c>, the 96-bit scaled decimal of .NET (#897): a 96-bit unsigned coefficient, a sign and a
/// power-of-ten scale 0…28, value = (−1)^s · c / 10^scale. The 128 storage bits are, from the top, the
/// flags word (scale in bits 16–23, sign in bit 31, every other bit 0), then the <c>hi</c>, <c>mid</c> and
/// <c>lo</c> words of the coefficient; <c>decimal.GetBits</c> lists the same words from <c>lo</c> up.
/// The arithmetic is that of <c>System.Decimal</c>: trailing zeros are kept, a result that does not fit
/// is rounded half to even to the largest scale it fits at, one whose integer part exceeds 96 bits traps
/// <c>Overflow</c>, a division by zero traps <c>DivideByZero</c>, and −0 is a value equal to 0. The rules,
/// the zero results and the conversions from and to <c>f32</c> and <c>f64</c> follow dotnet/runtime's
/// <c>Decimal.DecCalc.cs</c> (see THIRD-PARTY-NOTICE.DotNetRuntime.txt), computed on exact integers.
/// </summary>
public sealed class NetDecimalFormat : IArithmeticFloatFormat, ICheckedFloatFormat, IConvertingFloatFormat {

  /// <summary>The largest scale.</summary>
  public const int MaxScale = 28;

  /// <summary>The trap of a result whose integer part exceeds 96 bits.</summary>
  public const string OverflowTrap = "Overflow";

  /// <summary>The trap of a division or a remainder by zero.</summary>
  public const string DivideByZeroTrap = "DivideByZero";

  private const uint SignBit = 0x80000000;
  private const uint ReservedBits = 0x7F00FFFF;

  private static readonly BigInteger _limit = BigInteger.One << 96;

  /// <summary>The format.</summary>
  public static NetDecimalFormat Instance { get; } = new();

  private NetDecimalFormat() { }

  /// <inheritdoc />
  public TypeDescriptor Descriptor { get; } = new(new("netdec"), TypeFamily.DecimalFloat, 128, 32, true, ComputeClass.Arithmetic,
    ImmutableDictionary<string, string>.Empty);

  /// <inheritdoc />
  public int StorageBits => 128;

  /// <inheritdoc />
  public UInt128? CanonicalNaN => null;

  /// <summary>A value of the format: its sign, coefficient and scale.</summary>
  /// <param name="Negative">The sign bit.</param>
  /// <param name="Coefficient">The coefficient, below 2^96.</param>
  /// <param name="Scale">The scale, 0…28.</param>
  public readonly record struct Parts(bool Negative, BigInteger Coefficient, int Scale);

  /// <summary>The flags word of an encoding.</summary>
  /// <param name="bits">The encoding.</param>
  /// <returns>The flags.</returns>
  public static uint Flags(UInt128 bits) => (uint)(bits >> 96);

  /// <summary>The parts of an encoding.</summary>
  /// <param name="bits">The encoding.</param>
  /// <returns>The sign, the coefficient and the scale.</returns>
  public static Parts Unpack(UInt128 bits) {
    var flags = Flags(bits);
    return new((flags & SignBit) != 0, (BigInteger)(bits & ((UInt128.One << 96) - 1)), (int)((flags >> 16) & 0xFF));
  }

  /// <summary>The encoding of parts.</summary>
  /// <param name="negative">The sign bit.</param>
  /// <param name="coefficient">The coefficient, below 2^96.</param>
  /// <param name="scale">The scale, 0…28.</param>
  /// <returns>The encoding.</returns>
  public static UInt128 Pack(bool negative, BigInteger coefficient, int scale)
    => ((UInt128)((negative ? SignBit : 0u) | ((uint)scale << 16)) << 96) | (UInt128)coefficient;

  /// <summary>The text of an encoding as <c>decimal.ToString(CultureInfo.InvariantCulture)</c> writes it: every digit of the scale, no sign on a zero.</summary>
  /// <param name="bits">The encoding.</param>
  /// <returns>The text.</returns>
  public static string Format(UInt128 bits) {
    var (negative, coefficient, scale) = Unpack(bits);
    var digits = coefficient.ToString(CultureInfo.InvariantCulture).PadLeft(scale + 1, '0');
    var text = scale == 0 ? digits : $"{digits[..^scale]}.{digits[^scale..]}";
    return negative && !coefficient.IsZero ? "-" + text : text;
  }

  /// <summary>Why an encoding is no value: a scale above 28 or a reserved flag bit set.</summary>
  /// <param name="bits">The encoding.</param>
  /// <returns>The reason, or <see langword="null"/> for a value.</returns>
  public static string? Problem(UInt128 bits) {
    var flags = Flags(bits);
    var scale = (flags >> 16) & 0xFF;
    if ((flags & ReservedBits) != 0)
      return $"reserved flag bits are set in netdec constant 0x{bits:X32}";
    return scale > MaxScale ? $"netdec constant has scale {scale}, allowed 0..{MaxScale}" : null;
  }

  /// <inheritdoc />
  public Diagnostic? CheckConstant(UInt128 bits)
    => Problem(bits) is { } problem ? Diagnostic.Create(NetDecimalDiagnostics.InvalidConstant, null, problem) : null;

  /// <inheritdoc />
  public string? OperandTrap(UInt128 bits) => Problem(bits) is null ? null : "InvalidOperation";

  /// <inheritdoc />
  public ExactFloat Decode(UInt128 bits) {
    var (negative, coefficient, scale) = Unpack(bits);
    return coefficient.IsZero ? ExactFloat.Zero(negative) : ExactFloat.Of(negative, coefficient, -scale, 10);
  }

  private static FloatResult Value(bool negative, BigInteger coefficient, int scale, FloatFlags flags = FloatFlags.None)
    => new(Pack(negative, coefficient, scale), flags);

  private static FloatResult Overflow(FloatContext context, bool negative) => context.Range.Kind switch {
    RangePolicyKind.Trap => new(UInt128.Zero, FloatFlags.Overflow | FloatFlags.Inexact, context.Range.Label),
    RangePolicyKind.Saturate or RangePolicyKind.Clamp => Value(negative, _limit - 1, 0, FloatFlags.Overflow | FloatFlags.Inexact),
    _ => new(UInt128.Zero, FloatFlags.Overflow | FloatFlags.Inexact, OverflowTrap)
  };

  /// <summary><c>numerator / denominator</c> rounded to an integer in a mode, with whether it was inexact.</summary>
  private static (BigInteger Value, bool Inexact) RoundDivide(bool negative, BigInteger numerator, BigInteger denominator, RoundingMode mode) {
    var quotient = BigInteger.DivRem(numerator, denominator, out var remainder);
    if (remainder.IsZero)
      return (quotient, false);

    var twice = remainder * 2;
    var up = mode switch {
      RoundingMode.NearestEven => twice > denominator || (twice == denominator && !quotient.IsEven),
      RoundingMode.NearestAway => twice >= denominator,
      RoundingMode.TowardZero => false,
      RoundingMode.Up => !negative,
      _ => negative
    };
    return (up ? quotient + 1 : quotient, true);
  }

  /// <summary>
  /// DecCalc's <c>ScaleResult</c>: the exact non-negative integer <paramref name="value"/> at
  /// <paramref name="scale"/> (possibly above 28 or beyond 96 bits) reduced by the fewest digits that make
  /// the scale at most 28 and the truncated coefficient fit 96 bits, then rounded once; a carry to 2^96
  /// takes one digit more. <see langword="null"/> when even scale 0 does not fit.
  /// </summary>
  private static (BigInteger Coefficient, int Scale, bool Inexact)? Reduce(bool negative, BigInteger value, int scale, RoundingMode mode) {
    var cut = Math.Max(scale - MaxScale, 0);
    while (value / BigInteger.Pow(10, cut) >= _limit)
      ++cut;
    if (cut > scale)
      return null;
    if (cut == 0)
      return (value, scale, false);

    var (rounded, inexact) = RoundDivide(negative, value, BigInteger.Pow(10, cut), mode);
    if (rounded >= _limit) {
      if (++cut > scale)
        return null;
      (rounded, inexact) = RoundDivide(negative, value, BigInteger.Pow(10, cut), mode);
    }

    return (rounded, scale - cut, inexact);
  }

  private static FloatResult Reduced(bool negative, BigInteger value, int scale, FloatContext context)
    => Reduce(negative, value, scale, context.Mode) is var (coefficient, reduced, inexact)
      ? Value(negative, coefficient, reduced, inexact ? FloatFlags.Inexact : FloatFlags.None)
      : Overflow(context, negative);

  /// <inheritdoc />
  public FloatResult Add(UInt128 a, UInt128 b, FloatContext context) => AddSub(a, b, false, context);

  /// <inheritdoc />
  public FloatResult Subtract(UInt128 a, UInt128 b, FloatContext context) => AddSub(a, b, true, context);

  /// <summary>DecCalc's <c>DecAddSub</c>, with its signs of a zero result.</summary>
  private static FloatResult AddSub(UInt128 a, UInt128 b, bool subtract, FloatContext context) {
    var (na, ca, sa) = Unpack(a);
    var (nb, cb, sb) = Unpack(b);
    var opposite = subtract ^ (na != nb);
    if (sa < sb && ca.IsZero)
      return Value(na ^ opposite, cb, sb);
    if (sa > sb && cb.IsZero)
      return Value(na, ca, sa);

    // The operand of the smaller scale is scaled up; DecCalc swaps the operands when that is b, which
    // turns the sign of the difference around.
    var swapped = sa > sb;
    var scale = Math.Max(sa, sb);
    var (larger, smaller) = swapped ? (cb * BigInteger.Pow(10, sa - sb), ca) : (ca * BigInteger.Pow(10, sb - sa), cb);
    var sign = swapped && opposite ? !na : na;
    BigInteger result;
    if (opposite) {
      result = larger - smaller;
      if (result.Sign < 0) {
        result = -result;
        sign = !sign;
      }
    } else
      result = larger + smaller;

    return result < _limit ? Value(sign, result, scale) : Reduced(sign, result, scale, context);
  }

  /// <inheritdoc />
  public FloatResult Multiply(UInt128 a, UInt128 b, FloatContext context) {
    var (na, ca, sa) = Unpack(a);
    var (nb, cb, sb) = Unpack(b);
    var negative = na ^ nb;
    var scale = sa + sb;
    var product = ca * cb;
    if (ca <= uint.MaxValue && cb <= uint.MaxValue) {
      // Two 32-bit coefficients: the product fits 64 bits, so only the scale can be too large.
      if (scale <= MaxScale)
        return Value(negative, product, scale);
      if (scale > MaxScale + 19)
        return Value(false, BigInteger.Zero, 0);
      var (rounded, inexact) = RoundDivide(negative, product, BigInteger.Pow(10, scale - MaxScale), context.Mode);
      return Value(negative, rounded, MaxScale, inexact ? FloatFlags.Inexact : FloatFlags.None);
    }

    if (product.IsZero)
      return Value(false, BigInteger.Zero, 0);
    return product < _limit && scale <= MaxScale ? Value(negative, product, scale) : Reduced(negative, product, scale, context);
  }

  /// <inheritdoc />
  public FloatResult Divide(UInt128 a, UInt128 b, FloatContext context) {
    var (na, ca, sa) = Unpack(a);
    var (nb, cb, sb) = Unpack(b);
    if (cb.IsZero)
      return new(UInt128.Zero, FloatFlags.DivideByZero, DivideByZeroTrap);

    var negative = na ^ nb;
    var natural = sa - sb;
    if ((ca % cb).IsZero) {
      // Exact at the natural scale: kept there, or scaled up to 0 when it is negative.
      var quotient = ca / cb;
      if (natural >= 0)
        return Value(negative, quotient, natural);
      quotient *= BigInteger.Pow(10, -natural);
      return quotient < _limit ? Value(negative, quotient, 0) : Overflow(context, negative);
    }

    // Inexact at the natural scale: as many digits as fit 96 bits up to scale 28, the smallest scale
    // that is exact if one is reached on the way, rounded once, then trailing zeros removed.
    var best = natural;
    while (best < MaxScale && Scaled(ca, cb, best + 1 - natural) < _limit)
      ++best;
    if (best < 0)
      return Overflow(context, negative);

    for (var scale = Math.Max(natural, 0); scale <= best; ++scale)
      if ((ca * BigInteger.Pow(10, scale - natural) % cb).IsZero)
        return Value(negative, Scaled(ca, cb, scale - natural), scale);

    var (rounded, _) = RoundDivide(negative, ca * BigInteger.Pow(10, best - natural), cb, context.Mode);
    if (rounded >= _limit) {
      if (--best < 0)
        return Overflow(context, negative);
      (rounded, _) = RoundDivide(negative, ca * BigInteger.Pow(10, best - natural), cb, context.Mode);
    }

    while (best > 0 && (rounded % 10).IsZero) {
      rounded /= 10;
      --best;
    }

    return Value(negative, rounded, best, FloatFlags.Inexact);
  }

  private static BigInteger Scaled(BigInteger numerator, BigInteger denominator, int digits)
    => digits >= 0 ? numerator * BigInteger.Pow(10, digits) / denominator : numerator / (denominator * BigInteger.Pow(10, -digits));

  /// <inheritdoc />
  public FloatResult Remainder(UInt128 a, UInt128 b, FloatContext context) {
    var (na, ca, sa) = Unpack(a);
    var (_, cb, sb) = Unpack(b);
    if (cb.IsZero)
      return new(UInt128.Zero, FloatFlags.DivideByZero, DivideByZeroTrap);
    if (ca.IsZero)
      return new(a);

    // DecCalc's VarDecMod: |a| < |b| gives a as it is, |a| = |b| a zero of the larger scale, otherwise
    // the exact remainder with the sign of a at the larger scale.
    var scale = Math.Max(sa, sb);
    var (x, y) = (ca * BigInteger.Pow(10, scale - sa), cb * BigInteger.Pow(10, scale - sb));
    if (x < y)
      return new(a);
    return Value(na, x % y, scale);
  }

  /// <inheritdoc />
  public UInt128 Negate(UInt128 a) => a ^ ((UInt128)SignBit << 96);

  /// <inheritdoc />
  public UInt128 Abs(UInt128 a) => a & ~((UInt128)SignBit << 96);

  /// <inheritdoc />
  public FloatOrdering Compare(UInt128 a, UInt128 b, out FloatFlags flags) {
    flags = FloatFlags.None;
    var (na, ca, sa) = Unpack(a);
    var (nb, cb, sb) = Unpack(b);
    var scale = Math.Max(sa, sb);
    var x = ca * BigInteger.Pow(10, scale - sa) * (na ? -1 : 1);
    var y = cb * BigInteger.Pow(10, scale - sb) * (nb ? -1 : 1);
    var order = x.CompareTo(y);
    return order < 0 ? FloatOrdering.Less : order > 0 ? FloatOrdering.Greater : FloatOrdering.Equal;
  }

  /// <inheritdoc />
  public FloatResult Encode(ExactFloat value, FloatContext context) {
    switch (value.Kind) {
      case FloatKind.NaN:
      case FloatKind.Infinity:
        return Overflow(context, value.Negative);
      case FloatKind.Zero:
        // A decimal zero keeps its written scale (0.00 has scale 2), up to 28.
        return Value(value.Negative, BigInteger.Zero, value.Radix == 10 ? Math.Clamp(-value.Exponent, 0, MaxScale) : 0);
    }

    // A decimal value keeps its written scale (1.10 has scale 2); a binary one takes the smallest exact scale.
    if (value.Radix == 10)
      return value.Exponent >= 0
        ? Rational(value.Negative, value.Coefficient * BigInteger.Pow(10, value.Exponent), BigInteger.One, 0, context)
        : Rational(value.Negative, value.Coefficient, BigInteger.Pow(10, -value.Exponent), -value.Exponent, context);

    var (numerator, denominator) = value.Fraction();
    return this.Round(value.Negative, numerator, denominator, context);
  }

  /// <inheritdoc />
  public FloatResult Round(bool negative, BigInteger numerator, BigInteger denominator, FloatContext context) {
    // The smallest scale at which the value is exact: the power of 2 and of 5 in the reduced denominator.
    var divisor = BigInteger.GreatestCommonDivisor(numerator, denominator);
    var reduced = denominator / divisor;
    var twos = 0;
    var fives = 0;
    while (reduced.IsEven) {
      reduced >>= 1;
      ++twos;
    }

    while ((reduced % 5).IsZero) {
      reduced /= 5;
      ++fives;
    }

    var exact = reduced.IsOne ? Math.Max(twos, fives) : int.MaxValue;
    return Rational(negative, numerator, denominator, exact, context);
  }

  /// <summary>
  /// <c>±numerator / denominator</c> at the preferred scale (that of the written value, or the smallest exact
  /// one), or at the largest scale below it whose coefficient fits 96 bits, rounded once.
  /// </summary>
  private static FloatResult Rational(bool negative, BigInteger numerator, BigInteger denominator, int preferred, FloatContext context) {
    var scale = Math.Min(preferred, MaxScale);
    while (scale > 0 && numerator * BigInteger.Pow(10, scale) / denominator >= _limit)
      --scale;
    var (coefficient, inexact) = RoundDivide(negative, numerator * BigInteger.Pow(10, scale), denominator, context.Mode);
    if (coefficient >= _limit) {
      if (scale == 0)
        return Overflow(context, negative);
      (coefficient, inexact) = RoundDivide(negative, numerator * BigInteger.Pow(10, --scale), denominator, context.Mode);
    }

    var flags = inexact ? FloatFlags.Inexact : FloatFlags.None;
    if (coefficient.IsZero && inexact)
      flags |= FloatFlags.Underflow;
    return Value(negative, coefficient, scale, flags);
  }

  /// <inheritdoc />
  public FloatResult? ConvertFrom(IFloatFormat from, UInt128 bits, FloatContext context) {
    double input;
    bool single;
    switch (from.Descriptor.Id.Spelling) {
      case "f64":
        input = BitConverter.UInt64BitsToDouble((ulong)bits);
        single = false;
        break;
      case "f32":
        input = BitConverter.UInt32BitsToSingle((uint)bits);
        single = true;
        break;
      default:
        return null;
    }

    return NetDecimalConversions.FromBinary(input, single) is var (negative, coefficient, scale)
      ? Value(negative, coefficient, scale, SameValue(this.Decode(Pack(negative, coefficient, scale)), from.Decode(bits)) ? FloatFlags.None : FloatFlags.Inexact)
      : Overflow(context, BitConverter.DoubleToInt64Bits(input) < 0);
  }

  private static bool SameValue(ExactFloat a, ExactFloat b) {
    if (a.Kind != b.Kind)
      return false;
    if (a.Kind != FloatKind.Finite)
      return true;
    var (an, ad) = a.Fraction();
    var (bn, bd) = b.Fraction();
    return a.Negative == b.Negative && an * bd == bn * ad;
  }

  /// <inheritdoc />
  public FloatResult? ConvertTo(UInt128 bits, IFloatFormat to, FloatContext context) {
    switch (to.Descriptor.Id.Spelling) {
      case "f64":
        return new(BitConverter.DoubleToUInt64Bits(NetDecimalConversions.ToDouble(Unpack(bits))));
      case "f32":
        return new(BitConverter.SingleToUInt32Bits((float)NetDecimalConversions.ToDouble(Unpack(bits))));
      default:
        return null;
    }
  }

  /// <summary>The value of an encoding is the value of another one, as <c>decimal.Equals</c> says.</summary>
  /// <param name="a">The first encoding.</param>
  /// <param name="b">The second encoding.</param>
  /// <returns>Whether they are equal.</returns>
  public bool ValueEquals(UInt128 a, UInt128 b) => this.Compare(a, b, out _) == FloatOrdering.Equal;

  /// <summary>Every encoding a test names, by its text: <c>1.10</c> keeps scale 2.</summary>
  /// <param name="text">A decimal literal.</param>
  /// <returns>The encoding.</returns>
  /// <exception cref="ArgumentException">The literal has no netdec value.</exception>
  public UInt128 Parse(string text) {
    var result = this.Encode(FloatLiteral.Parse(text), new(RoundingMode.NearestEven, NanPolicy.Propagate, RangePolicy.Ieee));
    return result.Trapped ? throw new ArgumentException($"'{text}' has no netdec value", nameof(text)) : result.Bits;
  }

}
