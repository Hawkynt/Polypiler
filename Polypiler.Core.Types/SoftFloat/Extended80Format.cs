using System;
using System.Collections.Generic;
using System.Globalization;

namespace Polypiler.Core.Types.SoftFloat;

/// <summary>The class of an x87 double-extended encoding (Intel SDM vol. 1 §8.2.2, table 8-3).</summary>
public enum EncodingClass {

  /// <summary>A biased exponent of 1 to 32 766 with the integer bit set.</summary>
  Normal,

  /// <summary>Exponent 0, the integer bit clear and a non-zero fraction.</summary>
  Denormal,

  /// <summary>Exponent 0 with the integer bit set: accepted, its value is that of exponent 1.</summary>
  PseudoDenormal,

  /// <summary>Exponent 0 and a zero significand.</summary>
  Zero,

  /// <summary>Exponent 32 767, the integer bit set and a zero fraction.</summary>
  Infinity,

  /// <summary>Exponent 32 767, the integer bit and the quiet bit set.</summary>
  QuietNaN,

  /// <summary>Exponent 32 767, the integer bit set, the quiet bit clear and a non-zero fraction.</summary>
  SignallingNaN,

  /// <summary>The integer bit clear under a non-zero exponent: an unnormal, a pseudo-NaN or a pseudo-infinity.</summary>
  Unsupported

}

/// <summary>The diagnostics of the x87 double-extended format (#131).</summary>
public static class Extended80Diagnostics {

  /// <summary><c>PLY0206</c>: an <c>f80</c> constant whose encoding the x87 does not support.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Unsupported = new("PLY0206", DiagnosticSeverity.Error, ExitCode.InvalidSource, "f80 constant {0} is an unsupported x87 encoding ({1})", "types.f80.unsupported-encoding");

}

/// <summary>
/// <c>f80</c>, the x87 double-extended format (#131): sign 1, exponent 15 in excess 16 383, significand 64
/// with an explicit integer bit, stored in 10 bytes little-endian; held as the 80-bit integer
/// <c>sign·exponent·significand</c>, so 1.0 is <c>0x3FFF8000000000000000</c>. Every operation of #116 and
/// conversion of #117 rounds once to 64 significand bits in any of the five modes, and every normal
/// result has its integer bit set. The canonical quiet NaN is the x87 real indefinite
/// <c>0xFFFFC000000000000000</c>. A pseudo-denormal decodes as the denormal it equals and comes back
/// normalized; an unnormal, a pseudo-NaN and a pseudo-infinity are no value: a constant of one is
/// <c>PLY0206</c>, an operand of one traps <c>InvalidOperation</c>, and decoding one directly gives the
/// real indefinite as a signalling operand. The codec and rounding are Berkeley SoftFloat's
/// <c>extF80</c> ones as <see cref="BinaryFloatFormat"/> generalizes them (see THIRD-PARTY-NOTICE.SoftFloat.txt).
/// </summary>
public sealed class Extended80Format : BinaryFloatFormat, ICheckedFloatFormat {

  private const int ExponentShift = 64;
  private const int MaxField = 0x7FFF;
  private static readonly UInt128 _integerBit = UInt128.One << 63;
  private static readonly UInt128 _quietBit = UInt128.One << 62;
  private static readonly UInt128 _fractionMask = _integerBit - 1;

  /// <summary>The real indefinite, the x87's canonical quiet NaN.</summary>
  public static readonly UInt128 RealIndefinite = (UInt128.One << 79) | ((UInt128)MaxField << ExponentShift) | _integerBit | _quietBit;

  /// <summary>The format.</summary>
  public static Extended80Format Instance { get; } = new();

  private Extended80Format()
    : base(Describe("f80", 80, 16, ComputeClass.Arithmetic, 15, 63), 15, 63, explicitIntegerBit: true, canonicalNaN: RealIndefinite) { }

  /// <summary>The class of an encoding.</summary>
  /// <param name="bits">The encoding, in the low 80 bits.</param>
  /// <returns>The class.</returns>
  public static EncodingClass Validate(UInt128 bits) {
    var exponent = (int)((bits >> ExponentShift) & MaxField);
    var integer = (bits & _integerBit) != 0;
    var fraction = bits & _fractionMask;
    return exponent switch {
      0 when integer => EncodingClass.PseudoDenormal,
      0 => fraction == 0 ? EncodingClass.Zero : EncodingClass.Denormal,
      _ when !integer => EncodingClass.Unsupported,
      MaxField when fraction == 0 => EncodingClass.Infinity,
      MaxField => (fraction & _quietBit) != 0 ? EncodingClass.QuietNaN : EncodingClass.SignallingNaN,
      _ => EncodingClass.Normal
    };
  }

  /// <summary>What an unsupported encoding is, or <see langword="null"/> for any other.</summary>
  /// <param name="bits">The encoding.</param>
  /// <returns><c>unnormal</c>, <c>pseudo-NaN</c> or <c>pseudo-infinity</c>.</returns>
  public static string? UnsupportedKind(UInt128 bits) {
    if (Validate(bits) != EncodingClass.Unsupported)
      return null;
    if (((bits >> ExponentShift) & MaxField) != MaxField)
      return "unnormal";
    return (bits & _fractionMask) == 0 ? "pseudo-infinity" : "pseudo-NaN";
  }

  /// <inheritdoc />
  public override ExactFloat Decode(UInt128 bits)
    => Validate(bits & this.StorageMask) == EncodingClass.Unsupported ? ExactFloat.NaN(negative: true, signaling: true) : base.Decode(bits);

  /// <inheritdoc />
  public Diagnostic? CheckConstant(UInt128 bits)
    => UnsupportedKind(bits) is { } kind ? Diagnostic.Create(Extended80Diagnostics.Unsupported, null, Spell(bits), kind) : null;

  /// <inheritdoc />
  public string? OperandTrap(UInt128 bits) => Validate(bits) == EncodingClass.Unsupported ? "InvalidOperation" : null;

  /// <summary>The spelling of an encoding: 20 hex digits after <c>0x</c>.</summary>
  /// <param name="bits">The encoding.</param>
  /// <returns>The spelling.</returns>
  public static string Spell(UInt128 bits) => "0x" + bits.ToString("X20", CultureInfo.InvariantCulture);

}

/// <summary>The x87 double-extended format, <c>f80</c> (#131), and its conversions to and from <c>f32</c> and <c>f64</c>.</summary>
public sealed class Extended80Family : IFloatFormatFamily {

  /// <summary>The family.</summary>
  public static Extended80Family Instance { get; } = new();

  private Extended80Family() { }

  /// <inheritdoc />
  public string Pattern => "f80";

  /// <inheritdoc />
  public IReadOnlyList<IFloatFormat> Formats { get; } = [Extended80Format.Instance];

  /// <inheritdoc />
  public IReadOnlyList<ConversionContract> Conversions { get; } = [
    new(new("f32"), new("f80"), Exactness.Exact, "FloatConvert"),
    new(new("f64"), new("f80"), Exactness.Exact, "FloatConvert"),
    new(new("f80"), new("f32"), Exactness.Rounded, "FloatConvert"),
    new(new("f80"), new("f64"), Exactness.Rounded, "FloatConvert"),
    new(new("f16"), new("f80"), Exactness.Exact, "FloatConvert"),
    new(new("f80"), new("f16"), Exactness.Rounded, "FloatConvert"),
    new(new("f80"), new("f128"), Exactness.Exact, "FloatConvert"),
    new(new("f128"), new("f80"), Exactness.Rounded, "FloatConvert")
  ];

  /// <inheritdoc />
  public IFloatFormat? Parse(string spelling) => null;

}
