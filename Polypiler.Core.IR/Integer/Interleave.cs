using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IntegerOperations {

  /// <summary>
  /// The unsigned types whose doubled width the IR has: the operands of an interleave. A property, not
  /// a field: <see cref="_families"/> reads it while the class is initialized, before the fields of
  /// this file are.
  /// </summary>
  private static IrType[] Halves => [IrType.U8, IrType.U16, IrType.U32];

  /// <summary>The unsigned types of an even number of bytes: the operands of a deinterleave.</summary>
  private static IrType[] Wholes => [IrType.U16, IrType.U32, IrType.U64];

  /// <summary>The group size of the pairwise forms.</summary>
  private const int PairwiseGroup = 2;

  /// <summary>
  /// The interleave of two halves in groups of <c>g</c> bits and its inverse (#102; Warren, <i>Hacker's
  /// Delight</i>, 2nd ed., §7-2, the outer perfect shuffle when <c>g</c> is 1), each with its pairwise
  /// form, which is the same operation with groups of 2 bits. An interleave widens: its result has
  /// twice the bits of its operands. A deinterleave keeps the width and packs its two halves into it.
  /// </summary>
  private static IEnumerable<IntegerOperation> Interleaving => [
    new(IrIntrinsicOp.Interleave, [.. Halves.Select(type => (Doubled(type), (IReadOnlyList<IrType>)[type, type, IrType.I32]))],
      (result, types, arguments) => Interleave(types[0], Long(arguments, 0), Long(arguments, 1), Count(arguments, 2)), false),
    Same(IrIntrinsicOp.Deinterleave, Wholes, type => [type, IrType.I32], (_, types, arguments) => Deinterleave(types[0], Long(arguments, 0), Count(arguments, 1))),
    new(IrIntrinsicOp.PairwiseInterleave, [.. Halves.Select(type => (Doubled(type), (IReadOnlyList<IrType>)[type, type]))],
      (result, types, arguments) => Interleave(types[0], Long(arguments, 0), Long(arguments, 1), PairwiseGroup), false),
    Same(IrIntrinsicOp.PairwiseDeinterleave, Wholes, type => [type], (_, types, arguments) => Deinterleave(types[0], Long(arguments, 0), PairwiseGroup))
  ];

  /// <summary>The unsigned type of twice the bits of one of <see cref="Halves"/>.</summary>
  private static IrType Doubled(IrType type) => type.Bits switch {
    8 => IrType.U16,
    16 => IrType.U32,
    _ => IrType.U64
  };

  /// <summary>
  /// The groups of <paramref name="group"/> bits of two values, alternately: group <c>2j</c> of the result
  /// is group <c>j</c> of <paramref name="a"/>, group <c>2j + 1</c> group <c>j</c> of <paramref name="b"/>.
  /// </summary>
  /// <param name="type">The unsigned type of the operands, <c>u8</c>, <c>u16</c> or <c>u32</c>.</param>
  /// <param name="a">The value of the even groups.</param>
  /// <param name="b">The value of the odd groups.</param>
  /// <param name="group">The bits of a group, a divisor of the width of the type.</param>
  /// <returns>The interleaved value, of the unsigned type of twice the width.</returns>
  /// <exception cref="IrTrapException">The group size does not divide the width: an invalid operation.</exception>
  public static long Interleave(IrType type, long a, long b, int group) {
    var width = Width(type);
    Require(DividesWidth(group, width));
    var (even, odd) = (Pattern(type, a), Pattern(type, b));
    var ones = Ones(group);
    var result = 0UL;
    for (var start = 0; start < width; start += group) {
      result |= ((even >> start) & ones) << (2 * start);
      result |= ((odd >> start) & ones) << (2 * start + group);
    }

    return Value(Doubled(type), result);
  }

  /// <summary>
  /// The two halves an interleave in groups of <paramref name="group"/> bits makes a value of, packed:
  /// the even groups, its first operand, in the lower half of the result, the odd ones in the upper half.
  /// </summary>
  /// <param name="type">The unsigned type of the value, <c>u16</c>, <c>u32</c> or <c>u64</c>.</param>
  /// <param name="value">The interleaved value.</param>
  /// <param name="group">The bits of a group, a divisor of half the width of the type.</param>
  /// <returns>The even groups below the odd ones.</returns>
  /// <exception cref="IrTrapException">The group size does not divide half the width: an invalid operation.</exception>
  public static long Deinterleave(IrType type, long value, int group) {
    var half = Width(type) / 2;
    Require(DividesWidth(group, half));
    var bits = Pattern(type, value);
    var ones = Ones(group);
    var (even, odd) = (0UL, 0UL);
    for (var start = 0; start < half; start += group) {
      even |= ((bits >> (2 * start)) & ones) << start;
      odd |= ((bits >> (2 * start + group)) & ones) << start;
    }

    return Value(type, even | (odd << half));
  }

  /// <summary>Whether a group size is a positive divisor of a width.</summary>
  private static bool DividesWidth(int group, int width) => group >= 1 && group <= width && width % group == 0;

}
