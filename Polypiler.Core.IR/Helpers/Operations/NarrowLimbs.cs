// SPDX-License-Identifier: MIT
namespace Polypiler.Core.IR;

/// <summary>
/// The limb access of ADR 0303 (<see cref="IrIntrinsicOp.Limb"/>, <see cref="IrIntrinsicOp.WithLimb"/>) for a
/// target that has the integers of 32 and 64 bits: the shift and the mask. A profile of narrow limbs writes
/// the access itself, as its representation; every other target that meets it computes it with these.
/// </summary>
public static partial class HelperOperations {

  /// <summary>The limb of a width of 1 to 8 bits from a position of a <c>uint</c>; 0 outside.</summary>
  /// <param name="value">The integer.</param>
  /// <param name="position">The lowest bit of the limb.</param>
  /// <param name="width">The number of bits of the limb.</param>
  public static byte LimbOf32(uint value, int position, int width) {
    if (position < 0 || position >= 32 || width < 1 || width > 8)
      return 0;

    return (byte)((value >> position) & ((1u << width) - 1u));
  }

  /// <summary>The limb of a width of 1 to 8 bits from a position of a <c>ulong</c>; 0 outside.</summary>
  /// <param name="value">The integer.</param>
  /// <param name="position">The lowest bit of the limb.</param>
  /// <param name="width">The number of bits of the limb.</param>
  public static byte LimbOf64(ulong value, int position, int width) {
    if (position < 0 || position >= 64 || width < 1 || width > 8)
      return 0;

    return (byte)((value >> position) & ((1UL << width) - 1UL));
  }

  /// <summary>A <c>uint</c> with the limb of a width of 1 to 8 bits from a position replaced; unchanged outside.</summary>
  /// <param name="value">The integer.</param>
  /// <param name="position">The lowest bit of the limb.</param>
  /// <param name="width">The number of bits of the limb.</param>
  /// <param name="limb">The new limb.</param>
  public static uint WithLimbOf32(uint value, int position, int width, byte limb) {
    if (position < 0 || position >= 32 || width < 1 || width > 8)
      return value;

    var mask = ((1u << width) - 1u) << position;
    return (value & ~mask) | (((uint)limb << position) & mask);
  }

  /// <summary>A <c>ulong</c> with the limb of a width of 1 to 8 bits from a position replaced; unchanged outside.</summary>
  /// <param name="value">The integer.</param>
  /// <param name="position">The lowest bit of the limb.</param>
  /// <param name="width">The number of bits of the limb.</param>
  /// <param name="limb">The new limb.</param>
  public static ulong WithLimbOf64(ulong value, int position, int width, byte limb) {
    if (position < 0 || position >= 64 || width < 1 || width > 8)
      return value;

    var mask = ((1UL << width) - 1UL) << position;
    return (value & ~mask) | (((ulong)limb << position) & mask);
  }

}
