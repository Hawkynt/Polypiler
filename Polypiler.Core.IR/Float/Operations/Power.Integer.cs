// SPDX-License-Identifier: MIT
namespace Polypiler.Core.IR;

/// <summary>
/// <c>PowInteger</c>: a floating-point base raised to a signed 32-bit exponent, defined as <see cref="FloatOperations.Pow"/>
/// of IEEE 754-2019 §9.2.1 at the exponent's value (#649). It keeps every special case of <c>Pow</c>: an exponent 0 gives 1,
/// of a NaN too, and the sign of a negative base or of -0 follows the parity of the exponent.
/// </summary>
public static partial class FloatOperations {

  /// <summary>The largest magnitude of an <c>int</c> that every <c>float</c> holds exactly, 2^24.</summary>
  private const int ExactInSingle = 1 << 24;

  /// <summary>
  /// <paramref name="x"/> raised to <paramref name="n"/>, correctly rounded: <see cref="Pow"/> at <c>(x, n)</c>, which loses
  /// nothing, because every <c>int</c> is a <c>double</c>.
  /// </summary>
  /// <param name="x">The base.</param>
  /// <param name="n">The exponent.</param>
  /// <returns>The correctly rounded power.</returns>
  public static double PowInteger(double x, int n) => Pow(x, (double)n);

  /// <summary>
  /// <paramref name="x"/> raised to <paramref name="n"/> in single precision: <see cref="PowF"/> where the exponent is a
  /// <c>float</c> exactly, |n| ≤ 2^24, and otherwise the correctly rounded <c>double</c> power rounded once to <c>float</c>.
  /// A <c>float</c> exponent past 2^24 would round an odd <c>n</c> to an even one and lose the sign of a negative base.
  /// </summary>
  /// <param name="x">The base.</param>
  /// <param name="n">The exponent.</param>
  /// <returns>The power, within one unit in the last place.</returns>
  public static float PowIntegerF(float x, int n) {
    if (n >= -ExactInSingle && n <= ExactInSingle)
      return PowF(x, (float)n);

    return (float)Pow((double)x, (double)n);
  }

}
