using System;
using System.Numerics;

namespace Polypiler.Core.Types.SoftFloat;

/// <summary>
/// A floating-point format of the numeric families (#116, #886): how its bits decode into an exact
/// value and how an exact value is rounded into its bits. Every format registers one, the storage-only
/// ones included; conversions between any two formats are a decoding followed by one encoding.
/// </summary>
public interface IFloatFormat {

  /// <summary>The registered type of the format.</summary>
  TypeDescriptor Descriptor { get; }

  /// <summary>The bits of an encoding.</summary>
  int StorageBits { get; }

  /// <summary>The canonical quiet NaN, or <see langword="null"/> for a format without NaN.</summary>
  UInt128? CanonicalNaN { get; }

  /// <summary>The exact value of an encoding.</summary>
  /// <param name="bits">The encoding, in the low <see cref="StorageBits"/> bits.</param>
  /// <returns>The value.</returns>
  ExactFloat Decode(UInt128 bits);

  /// <summary>
  /// The encoding of an exact value, rounded once in the context's mode; a value beyond the format
  /// follows the context's range policy, a NaN its NaN policy.
  /// </summary>
  /// <param name="value">The value.</param>
  /// <param name="context">The rounding mode, the NaN and the range policies.</param>
  /// <returns>The encoding and the exceptions raised.</returns>
  FloatResult Encode(ExactFloat value, FloatContext context);

  /// <summary>The encoding of the non-zero value <c>±numerator / denominator</c>, rounded once.</summary>
  /// <param name="negative">The sign.</param>
  /// <param name="numerator">The numerator, positive.</param>
  /// <param name="denominator">The denominator, positive.</param>
  /// <param name="context">The rounding mode and the range policy.</param>
  /// <returns>The encoding and the exceptions raised.</returns>
  FloatResult Round(bool negative, BigInteger numerator, BigInteger denominator, FloatContext context);

}

/// <summary>
/// A format operations compute on directly (compute class <c>Arithmetic</c>): the operations of #116
/// on its encodings, each correctly rounded once in the context's mode.
/// </summary>
public interface IArithmeticFloatFormat : IFloatFormat {

  /// <summary><c>a + b</c>.</summary>
  /// <param name="a">The first operand.</param>
  /// <param name="b">The second operand.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The rounded sum.</returns>
  FloatResult Add(UInt128 a, UInt128 b, FloatContext context);

  /// <summary><c>a − b</c>.</summary>
  /// <param name="a">The first operand.</param>
  /// <param name="b">The second operand.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The rounded difference.</returns>
  FloatResult Subtract(UInt128 a, UInt128 b, FloatContext context);

  /// <summary><c>a · b</c>.</summary>
  /// <param name="a">The first operand.</param>
  /// <param name="b">The second operand.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The rounded product.</returns>
  FloatResult Multiply(UInt128 a, UInt128 b, FloatContext context);

  /// <summary><c>a / b</c>.</summary>
  /// <param name="a">The dividend.</param>
  /// <param name="b">The divisor.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The rounded quotient.</returns>
  FloatResult Divide(UInt128 a, UInt128 b, FloatContext context);

  /// <summary><c>FRem</c>: the truncating remainder of C's <c>fmod</c>, exact, with the sign of <paramref name="a"/>.</summary>
  /// <param name="a">The dividend.</param>
  /// <param name="b">The divisor.</param>
  /// <param name="context">The environment.</param>
  /// <returns>The remainder.</returns>
  FloatResult Remainder(UInt128 a, UInt128 b, FloatContext context);

  /// <summary><c>FNeg</c>: the value with the other sign; a bit operation that never signals.</summary>
  /// <param name="a">The operand.</param>
  /// <returns>The negated encoding.</returns>
  UInt128 Negate(UInt128 a);

  /// <summary><c>FAbs</c>: the value with a positive sign; a bit operation that never signals.</summary>
  /// <param name="a">The operand.</param>
  /// <returns>The absolute encoding.</returns>
  UInt128 Abs(UInt128 a);

  /// <summary>How two encodings compare; a signalling NaN raises <see cref="FloatFlags.Invalid"/>.</summary>
  /// <param name="a">The first operand.</param>
  /// <param name="b">The second operand.</param>
  /// <param name="flags">The exceptions raised.</param>
  /// <returns>The ordering.</returns>
  FloatOrdering Compare(UInt128 a, UInt128 b, out FloatFlags flags);

}
