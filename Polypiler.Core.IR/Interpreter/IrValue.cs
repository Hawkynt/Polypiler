using System;
using System.Globalization;
using System.Numerics;

namespace Polypiler.Core.IR.Interpreter;

/// <summary>
/// A scalar value of the IR as <see cref="IrInterpreter.Run"/> takes and gives it (#119): its type and its bit
/// pattern, independent of the host's integer and floating-point types. An integer of <c>n</c> bits holds
/// its two's-complement pattern, <c>0</c> to <c>2^n - 1</c>; a <c>bool</c> holds 0 or 1; an <c>f32</c> and an
/// <c>f64</c> hold their IEEE 754 encoding, so every NaN payload and the sign of a zero survive; a
/// <c>bigint</c>, which has no width, holds its value.
/// </summary>
public sealed record IrValue {

  /// <summary>Makes a value from its bit pattern.</summary>
  /// <param name="type">A scalar type (<see cref="IsScalar"/>).</param>
  /// <param name="bits">The bit pattern, within the width of the type.</param>
  /// <exception cref="ArgumentNullException"><paramref name="type"/> is <see langword="null"/>.</exception>
  /// <exception cref="ArgumentException"><paramref name="type"/> is no scalar type.</exception>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="bits"/> is no pattern of the type's width.</exception>
  public IrValue(IrType type, BigInteger bits) {
    ArgumentNullException.ThrowIfNull(type);
    if (!IsScalar(type))
      throw new ArgumentException($"{type} is no scalar type; a value of it does not cross as an {nameof(IrValue)}.", nameof(type));

    if (!type.IsBigInt && (bits.Sign < 0 || bits >= BigInteger.One << Width(type)))
      throw new ArgumentOutOfRangeException(nameof(bits), bits, $"no bit pattern of {type}");

    this.Type = type;
    this.Bits = bits;
  }

  /// <summary>The type.</summary>
  public IrType Type { get; }

  /// <summary>The bit pattern.</summary>
  public BigInteger Bits { get; }

  /// <summary>Whether values of a type cross as an <see cref="IrValue"/>: <c>bool</c>, the integers and the enums over them, <c>f32</c>, <c>f64</c> and <c>bigint</c>.</summary>
  /// <param name="type">The type.</param>
  /// <returns>Whether it is scalar.</returns>
  public static bool IsScalar(IrType type) {
    ArgumentNullException.ThrowIfNull(type);
    return type.Representation == IrType.Bool || type.IsInteger || type.IsFloat || type.IsBigInt;
  }

  /// <summary>A truth value.</summary>
  /// <param name="value">The value.</param>
  /// <returns>The <c>bool</c>.</returns>
  public static IrValue Of(bool value) => new(IrType.Bool, value ? 1 : 0);

  /// <summary>An integer of a type, or a truth value from 0 or 1.</summary>
  /// <param name="type">An integer type or <c>bool</c>.</param>
  /// <param name="value">The number, a value of the type.</param>
  /// <returns>The value.</returns>
  /// <exception cref="ArgumentException"><paramref name="type"/> is neither an integer type nor <c>bool</c>.</exception>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is no value of the type.</exception>
  public static IrValue Of(IrType type, long value) {
    ArgumentNullException.ThrowIfNull(type);
    if (!type.IsInteger && type.Representation != IrType.Bool)
      throw new ArgumentException($"{type} is neither an integer type nor bool.", nameof(type));

    var (low, high) = type.Representation == IrType.Bool ? (Int128.Zero, Int128.One) : (IrOperators.Minimum(type), IrOperators.Maximum(type));
    if (value < low || value > high)
      throw new ArgumentOutOfRangeException(nameof(value), value, $"no value of {type}");

    return new(type, value < 0 ? (BigInteger.One << type.Bits) + value : value);
  }

  /// <summary>An <c>u64</c>.</summary>
  /// <param name="value">The number.</param>
  /// <returns>The value.</returns>
  public static IrValue Of(ulong value) => new(IrType.U64, value);

  /// <summary>An <c>f32</c>.</summary>
  /// <param name="value">The number.</param>
  /// <returns>The value.</returns>
  public static IrValue Of(float value) => new(IrType.F32, (uint)BitConverter.SingleToInt32Bits(value));

  /// <summary>An <c>f64</c>.</summary>
  /// <param name="value">The number.</param>
  /// <returns>The value.</returns>
  public static IrValue Of(double value) => new(IrType.F64, (ulong)BitConverter.DoubleToInt64Bits(value));

  /// <summary>A <c>bigint</c>.</summary>
  /// <param name="value">The number.</param>
  /// <returns>The value.</returns>
  public static IrValue Of(BigInteger value) => new(IrType.BigInt, value);

  /// <summary>
  /// The number the value stands for: the signed or unsigned reading of an integer's pattern, 0 or 1 for a
  /// <c>bool</c>, the value of a <c>bigint</c>.
  /// </summary>
  /// <exception cref="InvalidOperationException">The value is a floating-point number.</exception>
  public BigInteger Number => this.Type.IsFloat
    ? throw new InvalidOperationException($"A value of {this.Type} is no integer.")
    : this.Type.IsSigned && this.Bits >= BigInteger.One << (this.Type.Bits - 1) ? this.Bits - (BigInteger.One << this.Type.Bits) : this.Bits;

  /// <summary>The floating-point number of an <c>f32</c> or an <c>f64</c>, an <c>f32</c> widened exactly.</summary>
  /// <exception cref="InvalidOperationException">The value is no floating-point number.</exception>
  public double Float => this.Type.Kind switch {
    IrTypeKind.F32 => BitConverter.Int32BitsToSingle((int)(uint)this.Bits),
    IrTypeKind.F64 => BitConverter.Int64BitsToDouble((long)(ulong)this.Bits),
    _ => throw new InvalidOperationException($"A value of {this.Type} is no floating-point number.")
  };

  /// <summary>
  /// The value as a trace and a test print it, the same on every host: an integer and a <c>bigint</c> in
  /// decimal, a <c>bool</c> as <c>true</c> or <c>false</c>, a floating-point number in the shortest form
  /// that reads back to the same bits.
  /// </summary>
  /// <returns>The text.</returns>
  public override string ToString() => this.Type switch {
    { IsFloat: true } => this.Type == IrType.F32
      ? ((float)this.Float).ToString("R", CultureInfo.InvariantCulture)
      : this.Float.ToString("R", CultureInfo.InvariantCulture),
    _ when this.Type == IrType.Bool => this.Bits.IsZero ? "false" : "true",
    _ => this.Number.ToString(CultureInfo.InvariantCulture)
  };

  /// <summary>The width of the bit pattern of a type of fixed width.</summary>
  private static int Width(IrType type) => type.Representation == IrType.Bool ? 1 : type.IsFloat ? type.Size * 8 : type.Bits;

}
