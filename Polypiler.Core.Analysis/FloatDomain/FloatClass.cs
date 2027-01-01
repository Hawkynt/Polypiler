using System;

namespace Polypiler.Core.Analysis.FloatDomain;

/// <summary>
/// The classes of a binary floating-point number, those of IEEE 754-2019 §5.7.2 with the two kinds of
/// NaN as one: a set of them is what a value may be.
/// </summary>
[Flags]
public enum FloatClass {

  /// <summary>No class: no value.</summary>
  None = 0,

  /// <summary>A NaN, quiet or signalling, of either sign.</summary>
  NaN = 1 << 0,

  /// <summary>Negative infinity.</summary>
  NegInfinity = 1 << 1,

  /// <summary>A negative normal number.</summary>
  NegNormal = 1 << 2,

  /// <summary>A negative subnormal number.</summary>
  NegSubnormal = 1 << 3,

  /// <summary>Negative zero.</summary>
  NegZero = 1 << 4,

  /// <summary>Positive zero.</summary>
  PosZero = 1 << 5,

  /// <summary>A positive subnormal number.</summary>
  PosSubnormal = 1 << 6,

  /// <summary>A positive normal number.</summary>
  PosNormal = 1 << 7,

  /// <summary>Positive infinity.</summary>
  PosInfinity = 1 << 8,

  /// <summary>Every class.</summary>
  All = (1 << 9) - 1

}

/// <summary>Sets of <see cref="FloatClass"/> and the class of a number.</summary>
public static class FloatClasses {

  /// <summary>The negative numbers that are not zero.</summary>
  public const FloatClass Negative = FloatClass.NegInfinity | FloatClass.NegNormal | FloatClass.NegSubnormal;

  /// <summary>The positive numbers that are not zero.</summary>
  public const FloatClass Positive = FloatClass.PosInfinity | FloatClass.PosNormal | FloatClass.PosSubnormal;

  /// <summary>Both zeros.</summary>
  public const FloatClass Zero = FloatClass.NegZero | FloatClass.PosZero;

  /// <summary>Both infinities.</summary>
  public const FloatClass Infinity = FloatClass.NegInfinity | FloatClass.PosInfinity;

  /// <summary>Every number that is not a NaN.</summary>
  public const FloatClass Numbers = FloatClass.All & ~FloatClass.NaN;

  /// <summary>Every finite number.</summary>
  public const FloatClass Finite = Numbers & ~Infinity;

  /// <summary>The numbers with the sign bit set.</summary>
  public const FloatClass SignSet = Negative | FloatClass.NegZero;

  /// <summary>The numbers with the sign bit clear.</summary>
  public const FloatClass SignClear = Positive | FloatClass.PosZero;

  /// <summary>The class of a binary64 number.</summary>
  /// <param name="value">The number.</param>
  /// <returns>Its class.</returns>
  public static FloatClass Of(double value) => Of(value, double.IsSubnormal(value));

  /// <summary>The class of a binary32 number.</summary>
  /// <param name="value">The number.</param>
  /// <returns>Its class.</returns>
  public static FloatClass Of(float value) => Of(value, float.IsSubnormal(value));

  /// <summary>The class of a number whose format has told whether it is subnormal.</summary>
  /// <param name="value">The number, exact in binary64.</param>
  /// <param name="subnormal">Whether the number is subnormal in its own format.</param>
  /// <returns>Its class.</returns>
  public static FloatClass Of(double value, bool subnormal) {
    if (double.IsNaN(value))
      return FloatClass.NaN;

    var negative = double.IsNegative(value);
    if (double.IsInfinity(value))
      return negative ? FloatClass.NegInfinity : FloatClass.PosInfinity;
    if (value == 0)
      return negative ? FloatClass.NegZero : FloatClass.PosZero;
    if (subnormal)
      return negative ? FloatClass.NegSubnormal : FloatClass.PosSubnormal;

    return negative ? FloatClass.NegNormal : FloatClass.PosNormal;
  }

  /// <summary>The classes of the negated values: the sign of every number turned, a NaN a NaN.</summary>
  /// <param name="classes">The classes.</param>
  /// <returns>The mirrored classes.</returns>
  public static FloatClass Negate(FloatClass classes) {
    var mirrored = classes & FloatClass.NaN;
    for (var bit = 1; bit < 9; ++bit)
      if (((int)classes & (1 << bit)) != 0)
        mirrored |= (FloatClass)(1 << (9 - bit));

    return mirrored;
  }

  /// <summary>The classes with every sign cleared: the magnitudes, a NaN a NaN.</summary>
  /// <param name="classes">The classes.</param>
  /// <returns>The non-negative classes of the same magnitudes.</returns>
  public static FloatClass Magnitude(FloatClass classes) => (classes & (FloatClass.NaN | SignClear)) | Negate(classes & SignSet);

  /// <summary>The magnitudes of a set of classes with a sign: the numbers of the same magnitudes with the sign bit set or clear.</summary>
  /// <param name="classes">The classes.</param>
  /// <param name="negative">Whether the sign bit is set.</param>
  /// <returns>The classes with that sign; a NaN stays.</returns>
  public static FloatClass WithSign(FloatClass classes, bool negative) {
    var magnitude = Magnitude(classes);
    return negative ? (magnitude & FloatClass.NaN) | Negate(magnitude & ~FloatClass.NaN) : magnitude;
  }

}
