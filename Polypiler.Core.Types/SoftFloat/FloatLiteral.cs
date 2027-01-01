using System;
using System.Globalization;
using System.Numerics;

namespace Polypiler.Core.Types.SoftFloat;

/// <summary>
/// The literals of float constants and test vectors: decimal numbers with an optional exponent
/// (<c>-118.625</c>, <c>5.9604645e-8</c>), powers of two (<c>2^-60</c>), <c>NaN</c>, <c>sNaN</c>,
/// <c>Infinity</c> and <c>inf</c> with an optional sign, and bit patterns <c>0x…</c>. A decimal literal
/// is read exactly, its exponent kept, so that a decimal format keeps the quantum it was written with.
/// </summary>
public static class FloatLiteral {

  /// <summary>The exact value of a literal that is no bit pattern.</summary>
  /// <param name="text">The literal.</param>
  /// <returns>The value: radix 10 for a decimal number, radix 2 for a power of two.</returns>
  /// <exception cref="FormatException">The text is no literal.</exception>
  public static ExactFloat Parse(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var body = text.Trim();
    var negative = body.StartsWith('-');
    if (body.StartsWith('-') || body.StartsWith('+'))
      body = body[1..];

    switch (body.ToLowerInvariant()) {
      case "nan" or "qnan":
        return ExactFloat.NaN(negative);
      case "snan":
        return ExactFloat.NaN(negative, signaling: true);
      case "inf" or "infinity" or "∞":
        return ExactFloat.Infinity(negative);
    }

    if (body.StartsWith("2^", StringComparison.Ordinal) && int.TryParse(body.AsSpan(2), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var power))
      return ExactFloat.Of(negative, BigInteger.One, power);

    var exponent = 0;
    var mark = body.IndexOfAny(['e', 'E']);
    if (mark >= 0) {
      exponent = int.Parse(body.AsSpan(mark + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
      body = body[..mark];
    }

    var point = body.IndexOf('.', StringComparison.Ordinal);
    var digits = point < 0 ? body : body.Remove(point, 1);
    if (digits.Length == 0 || !BigInteger.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var coefficient))
      throw new FormatException($"'{text}' is no float literal");
    if (point >= 0)
      exponent -= body.Length - point - 1;
    return ExactFloat.Of(negative, coefficient, exponent, 10);
  }

  /// <summary>Whether a literal is a bit pattern <c>0x…</c>.</summary>
  /// <param name="text">The literal.</param>
  /// <returns>Whether it is one.</returns>
  public static bool IsBits(string text) => text.Trim().StartsWith("0x", StringComparison.OrdinalIgnoreCase);

  /// <summary>The bits of a pattern <c>0x…</c>; underscores separate digits.</summary>
  /// <param name="text">The literal.</param>
  /// <returns>The bits.</returns>
  public static UInt128 Bits(string text) => UInt128.Parse(text.Trim()[2..].Replace("_", "", StringComparison.Ordinal), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

  /// <summary>The encoding of a literal in a format: a bit pattern as it is, any other literal rounded in a mode.</summary>
  /// <param name="text">The literal.</param>
  /// <param name="format">The format.</param>
  /// <param name="mode">The rounding mode; <see cref="RoundingMode.NearestEven"/> by default.</param>
  /// <returns>The encoding.</returns>
  public static UInt128 Encode(string text, IFloatFormat format, RoundingMode mode = RoundingMode.NearestEven) {
    ArgumentNullException.ThrowIfNull(format);
    return IsBits(text) ? Bits(text) : format.Encode(Parse(text), new(mode)).Bits;
  }

}
