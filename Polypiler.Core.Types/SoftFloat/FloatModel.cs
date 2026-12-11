using System;
using System.Numerics;

namespace Polypiler.Core.Types.SoftFloat;

/// <summary>The rounding-direction attributes of IEEE 754-2019 §4.3, spelled as the IR writes them.</summary>
public enum RoundingMode {

  /// <summary><c>rne</c>: to the nearest value, a tie to the one with an even least significant digit.</summary>
  NearestEven,

  /// <summary><c>rtz</c>: toward zero.</summary>
  TowardZero,

  /// <summary><c>rup</c>: toward positive infinity.</summary>
  Up,

  /// <summary><c>rdn</c>: toward negative infinity.</summary>
  Down,

  /// <summary><c>rna</c>: to the nearest value, a tie away from zero.</summary>
  NearestAway

}

/// <summary>The spellings of <see cref="RoundingMode"/> in IR text.</summary>
public static class RoundingModes {

  /// <summary>The spelling of a mode: <c>rne</c>, <c>rtz</c>, <c>rup</c>, <c>rdn</c> or <c>rna</c>.</summary>
  /// <param name="mode">The mode.</param>
  /// <returns>The spelling.</returns>
  public static string Spelling(this RoundingMode mode) => mode switch {
    RoundingMode.NearestEven => "rne",
    RoundingMode.TowardZero => "rtz",
    RoundingMode.Up => "rup",
    RoundingMode.Down => "rdn",
    RoundingMode.NearestAway => "rna",
    _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
  };

  /// <summary>The mode a spelling names, the alias <c>round-even</c> of <c>rne</c> included.</summary>
  /// <param name="spelling">The spelling.</param>
  /// <param name="mode">The mode.</param>
  /// <returns>Whether the spelling names a mode.</returns>
  public static bool TryParse(string spelling, out RoundingMode mode) {
    (var known, mode) = spelling switch {
      "rne" or "round-even" => (true, RoundingMode.NearestEven),
      "rtz" => (true, RoundingMode.TowardZero),
      "rup" => (true, RoundingMode.Up),
      "rdn" => (true, RoundingMode.Down),
      "rna" => (true, RoundingMode.NearestAway),
      _ => (false, RoundingMode.NearestEven)
    };
    return known;
  }

}

/// <summary>The exception flags of IEEE 754-2019 §7, in the bit order Berkeley TestFloat prints them.</summary>
[Flags]
public enum FloatFlags {

  /// <summary>No exception.</summary>
  None = 0,

  /// <summary>The result is not the exact value.</summary>
  Inexact = 1,

  /// <summary>The result is tiny and inexact; tininess is detected after rounding.</summary>
  Underflow = 2,

  /// <summary>The rounded result exceeds the largest finite value.</summary>
  Overflow = 4,

  /// <summary>An exact infinite result from finite operands: a division by zero, a pole.</summary>
  DivideByZero = 8,

  /// <summary>An operation without a usable result: 0/0, ∞ − ∞, a signalling NaN operand.</summary>
  Invalid = 16

}

/// <summary>Which NaN an operation produces when its result is NaN (#116).</summary>
public enum NanPolicy {

  /// <summary><c>nan=propagate</c>: the first NaN operand's payload, quieted (IEEE 754-2019 §6.2.3); the format's canonical NaN when no operand is NaN.</summary>
  Propagate,

  /// <summary><c>nan=canonical</c>: always the format's canonical quiet NaN.</summary>
  Canonical

}

/// <summary>What a value of a float format is.</summary>
public enum FloatKind {

  /// <summary>A zero, of either sign.</summary>
  Zero,

  /// <summary>A finite non-zero number.</summary>
  Finite,

  /// <summary>An infinity, of either sign.</summary>
  Infinity,

  /// <summary>Not a number.</summary>
  NaN

}

/// <summary>
/// The exact value of an encoding: <c>(−1)^Negative · Coefficient · Radix^Exponent</c> for a finite
/// number, the kind alone for the others. A NaN carries its payload left-aligned: <see cref="Payload"/>
/// holds the <see cref="PayloadBits"/> bits below the quiet bit, so that a conversion keeps its top bits
/// (IEEE 754-2019 §6.2.3). The decoding is exact: no format loses a digit here.
/// </summary>
/// <param name="Kind">What the value is.</param>
/// <param name="Negative">The sign.</param>
/// <param name="Coefficient">The coefficient of a finite value, not negative; 0 otherwise.</param>
/// <param name="Exponent">The exponent of <paramref name="Radix"/>.</param>
/// <param name="Radix">2, 10 or 16.</param>
/// <param name="Signaling">Whether a NaN is signalling.</param>
/// <param name="Payload">The payload of a NaN.</param>
/// <param name="PayloadBits">The width of the payload of a NaN.</param>
public readonly record struct ExactFloat(
  FloatKind Kind,
  bool Negative,
  BigInteger Coefficient,
  int Exponent,
  int Radix = 2,
  bool Signaling = false,
  BigInteger Payload = default,
  int PayloadBits = 0) {

  /// <summary>A zero.</summary>
  /// <param name="negative">The sign.</param>
  /// <returns>The value.</returns>
  public static ExactFloat Zero(bool negative = false) => new(FloatKind.Zero, negative, BigInteger.Zero, 0);

  /// <summary>An infinity.</summary>
  /// <param name="negative">The sign.</param>
  /// <returns>The value.</returns>
  public static ExactFloat Infinity(bool negative = false) => new(FloatKind.Infinity, negative, BigInteger.Zero, 0);

  /// <summary>A NaN without payload.</summary>
  /// <param name="negative">The sign.</param>
  /// <param name="signaling">Whether it signals.</param>
  /// <returns>The value.</returns>
  public static ExactFloat NaN(bool negative = false, bool signaling = false) => new(FloatKind.NaN, negative, BigInteger.Zero, 0, 2, signaling);

  /// <summary>A finite value, or a zero when the coefficient is 0.</summary>
  /// <param name="negative">The sign.</param>
  /// <param name="coefficient">The coefficient, not negative.</param>
  /// <param name="exponent">The exponent.</param>
  /// <param name="radix">The radix.</param>
  /// <returns>The value.</returns>
  public static ExactFloat Of(bool negative, BigInteger coefficient, int exponent, int radix = 2) {
    if (coefficient.Sign < 0)
      throw new ArgumentOutOfRangeException(nameof(coefficient), coefficient, "the coefficient is negative");
    return coefficient.IsZero ? new(FloatKind.Zero, negative, BigInteger.Zero, exponent, radix) : new(FloatKind.Finite, negative, coefficient, exponent, radix);
  }

  /// <summary>The value of an integer.</summary>
  /// <param name="value">The integer.</param>
  /// <returns>The value; 0 is a positive zero.</returns>
  public static ExactFloat OfInteger(BigInteger value) => Of(value.Sign < 0, BigInteger.Abs(value), 0);

  /// <summary>Whether the value is a NaN.</summary>
  public bool IsNaN => this.Kind == FloatKind.NaN;

  /// <summary>Whether the value is a zero or a finite number.</summary>
  public bool IsFinite => this.Kind is FloatKind.Zero or FloatKind.Finite;

  /// <summary>The magnitude of a finite value as a fraction <c>numerator / denominator</c>; 0/1 for a zero.</summary>
  /// <returns>The fraction, both parts positive.</returns>
  public (BigInteger Numerator, BigInteger Denominator) Fraction() {
    if (this.Kind != FloatKind.Finite)
      return (BigInteger.Zero, BigInteger.One);
    var scale = BigInteger.Pow(this.Radix, Math.Abs(this.Exponent));
    return this.Exponent >= 0 ? (this.Coefficient * scale, BigInteger.One) : (this.Coefficient, scale);
  }

  /// <summary>The value with the other sign.</summary>
  /// <returns>The negated value.</returns>
  public ExactFloat Negate() => this with { Negative = !this.Negative };

}

/// <summary>The result of an operation of a format: the bits, the exception flags it raised and, under a trapping range policy, the trap.</summary>
/// <param name="Bits">The encoding, in the low <see cref="IFloatFormat.StorageBits"/> bits.</param>
/// <param name="Flags">The exceptions raised.</param>
/// <param name="Trap">The label of the trap a range policy raised instead of a result; <see langword="null"/> otherwise.</param>
public readonly record struct FloatResult(UInt128 Bits, FloatFlags Flags = FloatFlags.None, string? Trap = null) {

  /// <summary>Whether a range policy trapped.</summary>
  public bool Trapped => this.Trap is not null;

}

/// <summary>How two values compare (IEEE 754-2019 §5.11).</summary>
public enum FloatOrdering {

  /// <summary>The first is less.</summary>
  Less,

  /// <summary>Both are equal; −0 equals +0.</summary>
  Equal,

  /// <summary>The first is greater.</summary>
  Greater,

  /// <summary>At least one is NaN.</summary>
  Unordered

}

/// <summary>What a format does with a value beyond its largest finite one (#889, #896, ADR 0002).</summary>
public enum RangePolicyKind {

  /// <summary><c>ieee</c>: overflow to ±∞ where the format has it, otherwise to NaN where it has one, as the rounding mode says.</summary>
  Ieee,

  /// <summary><c>sat</c>: overflow to the largest finite value of the sign.</summary>
  Saturate,

  /// <summary><c>clamp</c>: like <see cref="Saturate"/>, and a NaN to the largest finite value too.</summary>
  Clamp,

  /// <summary><c>trap &lt;label&gt;</c>: a value without an image raises the trap.</summary>
  Trap

}

/// <summary>A range policy of an encoding conversion.</summary>
/// <param name="Kind">The policy.</param>
/// <param name="Label">The trap label of <see cref="RangePolicyKind.Trap"/>.</param>
public readonly record struct RangePolicy(RangePolicyKind Kind, string? Label = null) {

  /// <summary>The IEEE default.</summary>
  public static RangePolicy Ieee { get; } = new(RangePolicyKind.Ieee);

  /// <summary>Saturation.</summary>
  public static RangePolicy Saturate { get; } = new(RangePolicyKind.Saturate);

  /// <summary>A trap.</summary>
  /// <param name="label">Its label.</param>
  /// <returns>The policy.</returns>
  public static RangePolicy TrapWith(string label) => new(RangePolicyKind.Trap, label);

  /// <inheritdoc />
  public override string ToString() => this.Kind switch {
    RangePolicyKind.Saturate => "sat",
    RangePolicyKind.Clamp => "clamp",
    RangePolicyKind.Trap => "trap " + this.Label,
    _ => "ieee"
  };

}

/// <summary>The environment an operation of a format runs in: its rounding mode, its NaN policy and the range policy of an encoding.</summary>
/// <param name="Mode">The rounding mode.</param>
/// <param name="Nan">The NaN policy.</param>
/// <param name="Range">The range policy; <see cref="RangePolicy.Ieee"/> by default.</param>
public readonly record struct FloatContext(RoundingMode Mode = RoundingMode.NearestEven, NanPolicy Nan = NanPolicy.Propagate, RangePolicy Range = default);
