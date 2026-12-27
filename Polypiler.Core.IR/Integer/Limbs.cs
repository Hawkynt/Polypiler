using System.Collections.Generic;

namespace Polypiler.Core.IR;

public static partial class IntegerOperations {

  /// <summary>
  /// The two 32-bit limbs of a 64-bit integer: the high one taken out, and the integer joined from
  /// both. The low limb is the conversion to <c>u32</c>, which every target has. A profile without a
  /// 64-bit integer of its own builds every operation on 64 bits from these (optimization O0075).
  /// </summary>
  private static IEnumerable<IntegerOperation> Limbs => [
    Fixed(IrIntrinsicOp.HighWord, IrType.U32, [IrType.I64], _ => [IrType.I64], (_, _, arguments) => HighWord(Long(arguments, 0))),
    Fixed(IrIntrinsicOp.JoinWords, IrType.I64, [IrType.U32], _ => [IrType.U32, IrType.U32], (_, _, arguments) => JoinWords(Long(arguments, 0), Long(arguments, 1))),
    Fixed(IrIntrinsicOp.Limb, IrType.U8, [IrType.U32, IrType.U64], type => [type, IrType.I32, IrType.I32],
      (_, types, arguments) => (long)Limb(types[0], Long(arguments, 0), Count(arguments, 1), Count(arguments, 2))),
    Same(IrIntrinsicOp.WithLimb, [IrType.U32, IrType.U64], type => [type, IrType.I32, IrType.I32, IrType.U8],
      (result, _, arguments) => WithLimb(result, Long(arguments, 0), Count(arguments, 1), Count(arguments, 2), Long(arguments, 3)))
  ];

  /// <summary>
  /// The limb of a narrow limb width (ADR 0303): the <paramref name="width"/> bits of a value from
  /// <paramref name="position"/> on, at the bottom; 0 for a position outside the type or a width
  /// outside 1 to 8.
  /// </summary>
  /// <param name="type">The type of the value.</param>
  /// <param name="value">The value, as it is carried.</param>
  /// <param name="position">The lowest bit of the limb.</param>
  /// <param name="width">The number of bits of the limb.</param>
  /// <returns>The limb.</returns>
  public static byte Limb(IrType type, long value, int position, int width) {
    if (!IsLimb(type, position, width))
      return 0;

    return (byte)((Pattern(type, value) >> position) & Ones(width));
  }

  /// <summary>
  /// The value with one limb replaced (ADR 0303): its <paramref name="width"/> bits from
  /// <paramref name="position"/> on are the lowest bits of <paramref name="limb"/>, those above the type
  /// dropped; the value unchanged for a position outside the type or a width outside 1 to 8.
  /// </summary>
  /// <param name="type">The type of the value.</param>
  /// <param name="value">The value, as it is carried.</param>
  /// <param name="position">The lowest bit of the limb.</param>
  /// <param name="width">The number of bits of the limb.</param>
  /// <param name="limb">The new limb.</param>
  /// <returns>The value, as it is carried.</returns>
  public static long WithLimb(IrType type, long value, int position, int width, long limb) {
    if (!IsLimb(type, position, width))
      return value;

    var mask = (Ones(width) << position) & Ones(type.Bits);
    return Value(type, (Pattern(type, value) & ~mask) | (((ulong)limb << position) & mask));
  }

  private static bool IsLimb(IrType type, int position, int width) => position >= 0 && position < type.Bits && width is >= 1 and <= 8;

  /// <summary>The upper 32 bits of a 64-bit integer, as a <c>u32</c> is carried.</summary>
  /// <param name="value">The integer.</param>
  /// <returns>The high limb.</returns>
  public static long HighWord(long value) => (long)((ulong)value >> 32);

  /// <summary>The 64-bit integer of a high and a low limb.</summary>
  /// <param name="high">The upper 32 bits, as a <c>u32</c> is carried.</param>
  /// <param name="low">The lower 32 bits, as a <c>u32</c> is carried.</param>
  /// <returns>The integer.</returns>
  public static long JoinWords(long high, long low) => (long)(((ulong)(uint)high << 32) | (uint)low);

}
