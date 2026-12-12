// SPDX-License-Identifier: MIT
namespace Polypiler.Core.IR;

/// <summary>
/// The operations of the IR that C# has no method for, as the helpers call them: each method is
/// imported as its operation (<see cref="HelperOperationSources.Intrinsics"/>), never as a function,
/// and its body computes the operation in .NET, so that the helpers run as ordinary C# as well.
/// </summary>
public static partial class HelperOperations {

  /// <summary>The operation <see cref="IrIntrinsicOp.RoundHalfUp"/>: ECMA-262's <c>Math.round</c>.</summary>
  /// <param name="value">The number.</param>
  public static double IntrinsicRoundHalfUp(double value) => RoundHalfUp(value);

  /// <summary>The operation <see cref="IrIntrinsicOp.ToInt32"/>: ECMA-262's <c>ToInt32</c>, which a helper takes a whole number within the range of <c>int</c> through.</summary>
  /// <param name="value">The number.</param>
  public static int IntrinsicToInt32(double value) => ToInt32(value);

  /// <summary>The operation <see cref="IrIntrinsicOp.ToUint32"/>: ECMA-262's <c>ToUint32</c>, which a helper takes a whole number within the range of <c>uint</c> through.</summary>
  /// <param name="value">The number.</param>
  public static uint IntrinsicToUint32(double value) => ToUint32(value);

  /// <summary>The operation <see cref="IrIntrinsicOp.HighWord"/>: the upper 32 bits of a <c>long</c>.</summary>
  /// <param name="value">The integer.</param>
  public static uint IntrinsicHighWord(long value) => (uint)((ulong)value >> 32);

  /// <summary>The operation <see cref="IrIntrinsicOp.JoinWords"/>: the <c>long</c> of a high and a low limb.</summary>
  /// <param name="high">The upper 32 bits.</param>
  /// <param name="low">The lower 32 bits.</param>
  public static long IntrinsicJoinWords(uint high, uint low) => (long)(((ulong)high << 32) | low);

  /// <summary>The operation <see cref="IrIntrinsicOp.Limb"/> on a <c>uint</c>: the limb of a width of 1 to 8 bits from a position on.</summary>
  /// <param name="value">The integer.</param>
  /// <param name="position">The lowest bit of the limb.</param>
  /// <param name="width">The number of bits of the limb.</param>
  public static byte IntrinsicLimb32(uint value, int position, int width)
    => position >= 0 && position < 32 && width >= 1 && width <= 8 ? (byte)((value >> position) & ((1u << width) - 1u)) : (byte)0;

  /// <summary>The operation <see cref="IrIntrinsicOp.Limb"/> on a <c>ulong</c>: the limb of a width of 1 to 8 bits from a position on.</summary>
  /// <param name="value">The integer.</param>
  /// <param name="position">The lowest bit of the limb.</param>
  /// <param name="width">The number of bits of the limb.</param>
  public static byte IntrinsicLimb64(ulong value, int position, int width)
    => position >= 0 && position < 64 && width >= 1 && width <= 8 ? (byte)((value >> position) & ((1UL << width) - 1UL)) : (byte)0;

  /// <summary>The operation <see cref="IrIntrinsicOp.WithLimb"/> on a <c>uint</c>: the integer with one limb replaced.</summary>
  /// <param name="value">The integer.</param>
  /// <param name="position">The lowest bit of the limb.</param>
  /// <param name="width">The number of bits of the limb.</param>
  /// <param name="limb">The new limb.</param>
  public static uint IntrinsicWithLimb32(uint value, int position, int width, byte limb) {
    if (position < 0 || position >= 32 || width < 1 || width > 8)
      return value;

    var mask = ((1u << width) - 1u) << position;
    return (value & ~mask) | (((uint)limb << position) & mask);
  }

  /// <summary>The operation <see cref="IrIntrinsicOp.WithLimb"/> on a <c>ulong</c>: the integer with one limb replaced.</summary>
  /// <param name="value">The integer.</param>
  /// <param name="position">The lowest bit of the limb.</param>
  /// <param name="width">The number of bits of the limb.</param>
  /// <param name="limb">The new limb.</param>
  public static ulong IntrinsicWithLimb64(ulong value, int position, int width, byte limb) {
    if (position < 0 || position >= 64 || width < 1 || width > 8)
      return value;

    var mask = ((1UL << width) - 1UL) << position;
    return (value & ~mask) | (((ulong)limb << position) & mask);
  }

}
