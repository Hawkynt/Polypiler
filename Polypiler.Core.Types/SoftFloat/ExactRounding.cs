using System;
using System.Numerics;

namespace Polypiler.Core.Types.SoftFloat;

/// <summary>
/// A positive value rounded to a format's digits: <c>Coefficient · radix^Exponent</c>, with what the
/// rounding observed on the way.
/// </summary>
/// <param name="Coefficient">The rounded coefficient; 0 when the value rounded to zero.</param>
/// <param name="Exponent">The exponent of the last digit of the coefficient (the quantum).</param>
/// <param name="Inexact">Whether the rounded value differs from the exact one.</param>
/// <param name="Overflow">Whether the rounded value's leading digit lies above the largest exponent.</param>
/// <param name="TinyBeforeRounding">Whether the exact value is below the smallest normal magnitude.</param>
/// <param name="TinyAfterRounding">Whether the value rounded with an unbounded exponent range is below the smallest normal magnitude.</param>
public readonly record struct RoundedValue(BigInteger Coefficient, int Exponent, bool Inexact, bool Overflow, bool TinyBeforeRounding, bool TinyAfterRounding);

/// <summary>
/// Correct rounding of an exact fraction to a radix, a precision and an exponent range, once. Every
/// format of the numeric families rounds through here, so that no result is ever rounded twice: the
/// operations compute the exact value with <see cref="BigInteger"/> and round it at the end, as Berkeley
/// SoftFloat's <c>softfloat_roundPackTo*</c> routines round their extended significands (see
/// THIRD-PARTY-NOTICE.SoftFloat.txt): the increment decided by the mode from the half-way comparison
/// and the sticky remainder, the carry out of the top digit renormalized, overflow decided on the
/// rounded value, tininess detected after or before rounding.
/// </summary>
public static class ExactRounding {

  /// <summary>
  /// Rounds <c>numerator / denominator</c> to at most <paramref name="precision"/> digits of
  /// <paramref name="radix"/>, whose last digit has an exponent of at least <paramref name="minQuantum"/>
  /// (the gradual-underflow range of a format with subnormals).
  /// </summary>
  /// <param name="negative">The sign, which the directed modes need.</param>
  /// <param name="numerator">The numerator, positive.</param>
  /// <param name="denominator">The denominator, positive.</param>
  /// <param name="radix">The radix, 2 or more.</param>
  /// <param name="precision">The digits of the coefficient, 1 or more.</param>
  /// <param name="minQuantum">The least exponent of the last digit, or <see cref="int.MinValue"/> for none.</param>
  /// <param name="maxExponent">The largest exponent of the leading digit, or <see cref="int.MaxValue"/> for none.</param>
  /// <param name="mode">The rounding mode.</param>
  /// <returns>The rounded value.</returns>
  /// <exception cref="ArgumentOutOfRangeException">A part is not positive, the radix is below 2 or the precision below 1.</exception>
  public static RoundedValue Round(bool negative, BigInteger numerator, BigInteger denominator, int radix, int precision, int minQuantum, int maxExponent, RoundingMode mode) {
    if (numerator.Sign <= 0)
      throw new ArgumentOutOfRangeException(nameof(numerator), numerator, "the numerator is not positive");
    if (denominator.Sign <= 0)
      throw new ArgumentOutOfRangeException(nameof(denominator), denominator, "the denominator is not positive");
    ArgumentOutOfRangeException.ThrowIfLessThan(radix, 2);
    ArgumentOutOfRangeException.ThrowIfLessThan(precision, 1);

    var leading = LeadingExponent(numerator, denominator, radix);
    var normalQuantum = leading - precision + 1;
    var quantum = minQuantum == int.MinValue ? normalQuantum : Math.Max(normalQuantum, minQuantum);
    var (coefficient, exponent, inexact) = ToQuantum(negative, numerator, denominator, radix, precision, quantum, mode);
    var top = coefficient.IsZero ? int.MinValue : exponent + Digits(coefficient, radix) - 1;
    var overflow = maxExponent != int.MaxValue && top > maxExponent;

    var tinyBefore = false;
    var tinyAfter = false;
    if (minQuantum != int.MinValue) {
      var minNormal = minQuantum + precision - 1;
      tinyBefore = leading < minNormal;
      if (tinyBefore) {
        var (unbounded, unboundedExponent, _) = ToQuantum(negative, numerator, denominator, radix, precision, normalQuantum, mode);
        tinyAfter = unboundedExponent + Digits(unbounded, radix) - 1 < minNormal;
      }
    }

    return new(coefficient, exponent, inexact, overflow, tinyBefore, tinyAfter);
  }

  /// <summary>
  /// Rounds <c>numerator / denominator</c> to a multiple of <c>radix^quantum</c>: the coefficient,
  /// carried into one more digit than <paramref name="precision"/> renormalized.
  /// </summary>
  private static (BigInteger Coefficient, int Exponent, bool Inexact) ToQuantum(bool negative, BigInteger numerator, BigInteger denominator, int radix, int precision, int quantum, RoundingMode mode) {
    BigInteger divisor;
    BigInteger dividend;
    if (quantum >= 0) {
      dividend = numerator;
      divisor = denominator * BigInteger.Pow(radix, quantum);
    } else {
      dividend = numerator * BigInteger.Pow(radix, -quantum);
      divisor = denominator;
    }

    var coefficient = BigInteger.DivRem(dividend, divisor, out var remainder);
    if (remainder.IsZero)
      return (coefficient, quantum, false);

    if (Increment(negative, coefficient, (remainder * 2).CompareTo(divisor), mode))
      ++coefficient;
    if (coefficient == BigInteger.Pow(radix, precision)) {
      coefficient /= radix;
      ++quantum;
    }

    return (coefficient, quantum, true);
  }

  /// <summary>Whether an inexact result rounds away from its truncation.</summary>
  /// <param name="negative">The sign of the value.</param>
  /// <param name="truncated">The truncated coefficient.</param>
  /// <param name="half">The comparison of the remainder with half a quantum: negative below, 0 at, positive above.</param>
  /// <param name="mode">The rounding mode.</param>
  /// <returns>Whether to add one quantum.</returns>
  public static bool Increment(bool negative, BigInteger truncated, int half, RoundingMode mode) => mode switch {
    RoundingMode.NearestEven => half > 0 || (half == 0 && !truncated.IsEven),
    RoundingMode.NearestAway => half >= 0,
    RoundingMode.TowardZero => false,
    RoundingMode.Up => !negative,
    RoundingMode.Down => negative,
    _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
  };

  /// <summary>Rounds <c>numerator / denominator</c> to an integer in a mode.</summary>
  /// <param name="negative">The sign of the value.</param>
  /// <param name="numerator">The numerator, not negative.</param>
  /// <param name="denominator">The denominator, positive.</param>
  /// <param name="mode">The rounding mode.</param>
  /// <param name="inexact">Whether the integer differs from the value.</param>
  /// <returns>The magnitude of the rounded integer.</returns>
  public static BigInteger ToInteger(bool negative, BigInteger numerator, BigInteger denominator, RoundingMode mode, out bool inexact) {
    var quotient = BigInteger.DivRem(numerator, denominator, out var remainder);
    inexact = !remainder.IsZero;
    return inexact && Increment(negative, quotient, (remainder * 2).CompareTo(denominator), mode) ? quotient + 1 : quotient;
  }

  /// <summary>The exponent of the leading digit of <c>numerator / denominator</c>: <c>floor(log_radix(n / d))</c>.</summary>
  /// <param name="numerator">The numerator, positive.</param>
  /// <param name="denominator">The denominator, positive.</param>
  /// <param name="radix">The radix.</param>
  /// <returns>The exponent.</returns>
  public static int LeadingExponent(BigInteger numerator, BigInteger denominator, int radix) {
    var estimate = (int)Math.Floor((BigInteger.Log(numerator) - BigInteger.Log(denominator)) / Math.Log(radix));
    while (Compare(numerator, denominator, radix, estimate) < 0)
      --estimate;
    while (Compare(numerator, denominator, radix, estimate + 1) >= 0)
      ++estimate;
    return estimate;
  }

  /// <summary>The number of digits of a positive integer in a radix; 1 for 0.</summary>
  /// <param name="value">The integer, not negative.</param>
  /// <param name="radix">The radix.</param>
  /// <returns>The digits.</returns>
  public static int Digits(BigInteger value, int radix) {
    if (value.IsZero)
      return 1;
    var digits = (int)Math.Floor(BigInteger.Log(value) / Math.Log(radix)) + 1;
    while (digits > 1 && BigInteger.Pow(radix, digits - 1) > value)
      --digits;
    while (BigInteger.Pow(radix, digits) <= value)
      ++digits;
    return digits;
  }

  /// <summary>The sign of <c>numerator − denominator · radix^exponent</c>.</summary>
  private static int Compare(BigInteger numerator, BigInteger denominator, int radix, int exponent)
    => exponent >= 0
      ? numerator.CompareTo(denominator * BigInteger.Pow(radix, exponent))
      : (numerator * BigInteger.Pow(radix, -exponent)).CompareTo(denominator);

}
