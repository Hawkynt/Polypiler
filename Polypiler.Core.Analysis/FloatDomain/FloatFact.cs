using System;
using Polypiler.Core.IR;

namespace Polypiler.Core.Analysis.FloatDomain;

/// <summary>
/// The fact of the floating-point domain (#347) about a value: the classes it may be in, a closed interval
/// that holds every value that is no NaN (<see cref="Min"/> and <see cref="Max"/>, <see langword="null"/>
/// where unbounded; the zeros compare equal), and whether every finite value is integral. A fact made by
/// <see cref="Of"/> is normalized: a class the interval excludes is dropped, the interval narrowed to the
/// signs the classes allow. <see cref="Unknown"/> is every class, no interval, not integral;
/// <see cref="Unreachable"/> no class.
/// </summary>
/// <param name="Classes">The classes the value may be in.</param>
/// <param name="Min">The smallest value that is no NaN; <see langword="null"/> for no bound.</param>
/// <param name="Max">The largest value that is no NaN; <see langword="null"/> for no bound.</param>
/// <param name="Integral">Whether every finite value is an integer.</param>
public readonly record struct FloatFact(FloatClass Classes, double? Min, double? Max, bool Integral) : IFact<FloatFact> {

  /// <summary>Any value.</summary>
  public static FloatFact Unknown { get; } = new(FloatClass.All, null, null, false);

  /// <summary>No value: the fact of a point no execution reaches.</summary>
  public static FloatFact Unreachable { get; } = new(FloatClass.None, null, null, false);

  /// <inheritdoc/>
  public static IFactDomain<FloatFact> Domain => FloatDomain.Instance;

  /// <summary>Whether the value may be a NaN.</summary>
  public bool CanBeNaN => (this.Classes & FloatClass.NaN) != 0;

  /// <summary>Whether the value may be the negative zero.</summary>
  public bool CanBeNegativeZero => (this.Classes & FloatClass.NegZero) != 0;

  /// <summary>Whether the value may be smaller than zero: a negative number other than the negative zero.</summary>
  public bool CanBeNegative => (this.Classes & FloatClasses.Negative) != 0;

  /// <summary>Whether the value is finite: no NaN, no infinity.</summary>
  public bool IsFinite => (this.Classes & ~FloatClasses.Finite) == 0;

  /// <summary>Whether the value is a number not below zero: no NaN, no negative number other than the negative zero.</summary>
  public bool IsNonNegative => (this.Classes & (FloatClass.NaN | FloatClasses.Negative)) == 0;

  /// <summary>Whether this is <see cref="Unknown"/>.</summary>
  public bool IsUnknown => this == Unknown;

  /// <summary>Whether this is <see cref="Unreachable"/>.</summary>
  public bool IsUnreachable => this.Classes == FloatClass.None;

  /// <summary>Whether the value may be a number other than a NaN.</summary>
  public bool HasNumbers => (this.Classes & FloatClasses.Numbers) != 0;

  /// <summary>The lower bound of the numbers, negative infinity where unbounded.</summary>
  public double Low => this.Min ?? double.NegativeInfinity;

  /// <summary>The upper bound of the numbers, positive infinity where unbounded.</summary>
  public double High => this.Max ?? double.PositiveInfinity;

  /// <summary>The single binary64 value a fact allows, the sign of a zero included.</summary>
  /// <param name="value">The value.</param>
  /// <returns>The fact; its integral flag set for an integral number.</returns>
  public static FloatFact Constant(double value) => Constant(value, double.IsSubnormal(value));

  /// <summary>The single binary32 value a fact allows, the sign of a zero included.</summary>
  /// <param name="value">The value.</param>
  /// <returns>The fact; its integral flag set for an integral number.</returns>
  public static FloatFact Constant(float value) => Constant(value, float.IsSubnormal(value));

  /// <summary>The single value a fact allows, its format having told whether it is subnormal.</summary>
  /// <param name="value">The value, exact in binary64.</param>
  /// <param name="subnormal">Whether the value is subnormal in its format.</param>
  /// <returns>The fact; its integral flag set for an integral number.</returns>
  public static FloatFact Constant(double value, bool subnormal) => double.IsNaN(value)
    ? new(FloatClass.NaN, null, null, false)
    : Of(FloatClasses.Of(value, subnormal), value, value, double.IsFinite(value) && Math.Floor(value) == value);

  /// <summary>
  /// A normalized fact: bounds at an infinity become <see langword="null"/>, a NaN bound no bound; the classes the
  /// interval excludes are dropped (signs, zeros, infinities, and with the integral flag the subnormals and
  /// the non-zero numbers inside (−1, 1)); the interval narrows to the signs the classes allow.
  /// </summary>
  /// <param name="classes">The classes.</param>
  /// <param name="min">The lower bound.</param>
  /// <param name="max">The upper bound.</param>
  /// <param name="integral">Whether every finite value is integral.</param>
  /// <returns>The fact.</returns>
  public static FloatFact Of(FloatClass classes, double? min, double? max, bool integral) {
    var low = min is { } a && !double.IsNaN(a) ? a : double.NegativeInfinity;
    var high = max is { } b && !double.IsNaN(b) ? b : double.PositiveInfinity;
    for (var pass = 0; pass < 2; ++pass) {
      if (low > 0)
        classes &= ~(FloatClasses.SignSet | FloatClass.PosZero);
      else if (low == 0)
        classes &= ~FloatClasses.Negative;
      else if (low > double.NegativeInfinity)
        classes &= ~FloatClass.NegInfinity;

      if (high < 0)
        classes &= ~(FloatClasses.SignClear | FloatClass.NegZero);
      else if (high == 0)
        classes &= ~FloatClasses.Positive;
      else if (high < double.PositiveInfinity)
        classes &= ~FloatClass.PosInfinity;

      if (high == double.NegativeInfinity)
        classes &= FloatClass.NaN | FloatClass.NegInfinity;
      if (low == double.PositiveInfinity)
        classes &= FloatClass.NaN | FloatClass.PosInfinity;

      if (integral) {
        classes &= ~(FloatClass.NegSubnormal | FloatClass.PosSubnormal);
        if (low > -1)
          classes &= ~FloatClass.NegNormal;
        if (high < 1)
          classes &= ~FloatClass.PosNormal;
      }

      if (low > high)
        classes &= FloatClass.NaN;
      if ((classes & FloatClasses.Numbers) == 0)
        return new(classes, null, null, false);

      if ((classes & FloatClasses.Negative) == 0)
        low = Math.Max(low, 0);
      if ((classes & FloatClasses.Positive) == 0)
        high = Math.Min(high, 0);
      if ((classes & FloatClasses.Numbers) == FloatClass.PosInfinity)
        low = double.PositiveInfinity;
      if ((classes & FloatClasses.Numbers) == FloatClass.NegInfinity)
        high = double.NegativeInfinity;
    }

    // A fact whose finite values can only be zeros is integral; the zeros compare equal, a bound at zero is kept as the positive one.
    integral |= (classes & FloatClasses.Finite & ~FloatClasses.Zero) == 0;
    return new(classes, low == double.NegativeInfinity ? null : low == 0 ? 0.0 : low, high == double.PositiveInfinity ? null : high == 0 ? 0.0 : high, integral);
  }

  /// <summary>Whether a constant is one of the values of the fact.</summary>
  /// <param name="constant">A floating-point constant.</param>
  /// <returns>Whether the fact allows it.</returns>
  public bool Allows(IrConst constant) {
    ArgumentNullException.ThrowIfNull(constant);
    var value = IrOperators.Float(constant.Type, constant.Value);
    var subnormal = constant.Type.Representation == IrType.F32 ? float.IsSubnormal((float)value) : double.IsSubnormal(value);
    if ((this.Classes & FloatClasses.Of(value, subnormal)) == 0)
      return false;
    if (double.IsNaN(value))
      return true;

    return value >= this.Low && value <= this.High && (!this.Integral || !double.IsFinite(value) || Math.Floor(value) == value);
  }

  /// <inheritdoc/>
  public override string ToString() => FloatDomain.Instance.Describe(this);

}
